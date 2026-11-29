param(
    [string]$Repository = 'luisfbcudj94/controleo',
    [string]$ResourceGroup = 'projects',
    [string]$FunctionAppName = 'controleo-api',
    [string]$StaticWebAppName = 'controleo-web',
    [string]$IdentityName = 'controleo-github-production'
)

$ErrorActionPreference = 'Stop'

function Invoke-AzureJson {
    param([string[]]$Arguments)
    $result = & az @Arguments --output json --only-show-errors
    if ($LASTEXITCODE -ne 0) { throw 'Azure command failed.' }
    if ($result) { return ($result | ConvertFrom-Json) }
}

# Use the existing Git credential manager or an explicitly supplied token.
# Never print credentials or persist them in the repository.
$token = $env:GH_TOKEN
if (-not $token) { $token = $env:GITHUB_TOKEN }
if (-not $token) {
    $env:GIT_TERMINAL_PROMPT = '0'
    $env:GCM_INTERACTIVE = 'Never'
    $credential = "url=https://github.com/$Repository.git`n`n" | git credential fill
    if ($LASTEXITCODE -ne 0) { throw 'Sign in to GitHub with Git Credential Manager, or set GH_TOKEN.' }
    $line = $credential | Where-Object { $_ -like 'password=*' } | Select-Object -First 1
    if ($line) { $token = $line.Substring(9) }
}
if (-not $token) { throw 'GitHub credentials are required.' }
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28' }
$api = "https://api.github.com/repos/$Repository"

function Invoke-GitHub {
    param([string]$Method, [string]$Path, $Payload)
    $params = @{ Method = $Method; Uri = "$api/$Path"; Headers = $headers }
    if ($null -ne $Payload) {
        $params.ContentType = 'application/json'
        $params.Body = $Payload | ConvertTo-Json -Depth 20 -Compress
    }
    Invoke-RestMethod @params
}

$repositoryInfo = Invoke-RestMethod -Uri $api -Headers $headers
if (-not $repositoryInfo.permissions.admin) { throw 'GitHub repository administrator access is required.' }
$account = Invoke-AzureJson -Arguments @('account', 'show')
$subscriptionScope = "/subscriptions/$($account.id)"
$resourceScope = "$subscriptionScope/resourceGroups/$ResourceGroup"
$functionScope = "$resourceScope/providers/Microsoft.Web/sites/$FunctionAppName"
$staticScope = "$resourceScope/providers/Microsoft.Web/staticSites/$StaticWebAppName"
$resourceGroupInfo = Invoke-AzureJson -Arguments @('group', 'show', '--name', $ResourceGroup)

$identities = @(Invoke-AzureJson -Arguments @('identity', 'list', '--resource-group', $ResourceGroup))
$identity = $identities | Where-Object name -eq $IdentityName | Select-Object -First 1
if (-not $identity) {
    $identity = Invoke-AzureJson -Arguments @('identity', 'create', '--resource-group', $ResourceGroup, '--name', $IdentityName, '--location', $resourceGroupInfo.location)
}

$subject = "repo:${Repository}:environment:production"
$federations = @(Invoke-AzureJson -Arguments @('identity', 'federated-credential', 'list', '--resource-group', $ResourceGroup, '--identity-name', $IdentityName))
if (-not ($federations | Where-Object { $_.subject -eq $subject -and $_.issuer -eq 'https://token.actions.githubusercontent.com' })) {
    $null = Invoke-AzureJson -Arguments @('identity', 'federated-credential', 'create', '--resource-group', $ResourceGroup, '--identity-name', $IdentityName, '--name', 'github-production', '--issuer', 'https://token.actions.githubusercontent.com', '--subject', $subject, '--audiences', 'api://AzureADTokenExchange')
}

# Static Web Apps needs listSecrets, which Website Contributor does not include.
# This custom role can only read that site and retrieve its deployment token.
$roleName = 'Controleo Static Web App deployment token reader'
$roles = @(Invoke-AzureJson -Arguments @('role', 'definition', 'list', '--name', $roleName))
if ($roles.Count -eq 0) {
    $role = @{
        Name = $roleName; IsCustom = $true
        Description = 'Read the Controleo Static Web App deployment token during GitHub OIDC deployment.'
        Actions = @('Microsoft.Web/staticSites/read', 'Microsoft.Web/staticSites/listSecrets/action')
        NotActions = @(); DataActions = @(); NotDataActions = @()
        AssignableScopes = @($resourceScope)
    }
    $tempRole = Join-Path ([IO.Path]::GetTempPath()) ("controleo-role-" + [guid]::NewGuid().ToString('N') + '.json')
    try {
        $role | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $tempRole -Encoding UTF8
        $null = Invoke-AzureJson -Arguments @('role', 'definition', 'create', '--role-definition', $tempRole)
    } finally { Remove-Item -LiteralPath $tempRole -ErrorAction SilentlyContinue }
}

foreach ($grant in @(
    @{ Role = 'Website Contributor'; Scope = $functionScope },
    @{ Role = $roleName; Scope = $staticScope }
)) {
    $assignments = @(Invoke-AzureJson -Arguments @('role', 'assignment', 'list', '--scope', $grant.Scope))
    if (-not ($assignments | Where-Object { $_.principalId -eq $identity.principalId -and $_.roleDefinitionName -eq $grant.Role })) {
        $null = Invoke-AzureJson -Arguments @('role', 'assignment', 'create', '--assignee-object-id', $identity.principalId, '--assignee-principal-type', 'ServicePrincipal', '--role', $grant.Role, '--scope', $grant.Scope)
    }
}

# Approval is on the PR; deployments do not require a second approval.
$null = Invoke-GitHub -Method PUT -Path 'environments/production' -Payload @{
    wait_timer = 0
    deployment_branch_policy = @{ protected_branches = $false; custom_branch_policies = $true }
}
$policies = Invoke-GitHub -Method GET -Path 'environments/production/deployment-branch-policies'
if (-not ($policies.branch_policies | Where-Object { $_.name -eq 'main' -and $_.type -eq 'branch' })) {
    $null = Invoke-GitHub -Method POST -Path 'environments/production/deployment-branch-policies' -Payload @{ name = 'main'; type = 'branch' }
}
$existingVariables = Invoke-GitHub -Method GET -Path 'environments/production/variables'
$variables = @{ AZURE_CLIENT_ID = $identity.clientId; AZURE_TENANT_ID = $account.tenantId; AZURE_SUBSCRIPTION_ID = $account.id }
foreach ($entry in $variables.GetEnumerator()) {
    $exists = $existingVariables.variables | Where-Object name -eq $entry.Key
    $method = if ($exists) { 'PATCH' } else { 'POST' }
    $path = if ($exists) { "environments/production/variables/$($entry.Key)" } else { 'environments/production/variables' }
    $null = Invoke-GitHub -Method $method -Path $path -Payload @{ name = $entry.Key; value = $entry.Value }
}

# On this personal repository the owner is the sole repository administrator.
# The owner bypasses only the update restriction. Classic protection requires a PR.
# Independent classic protection keeps CI mandatory even for that administrator.
if ($repositoryInfo.owner.type -ne 'User') { throw 'Owner-only merge policy requires a personal repository.' }
$ruleName = 'Owner merges via pull request'
$rule = @{
    name = $ruleName; target = 'branch'; enforcement = 'active'
    conditions = @{ ref_name = @{ include = @('refs/heads/dev','refs/heads/main'); exclude = @() } }
    bypass_actors = @(@{ actor_id = $repositoryInfo.owner.id; actor_type = 'User'; bypass_mode = 'always' })
    rules = @(@{ type = 'update' })
}
$existing = (Invoke-GitHub -Method GET -Path 'rulesets') | Where-Object name -eq $ruleName
if ($existing) {
    $null = Invoke-GitHub -Method PUT -Path "rulesets/$($existing.id)" -Payload $rule
} else {
    $null = Invoke-GitHub -Method POST -Path 'rulesets' -Payload $rule
}
foreach ($branch in @('dev', 'main')) {
    $null = Invoke-GitHub -Method PUT -Path "branches/$branch/protection" -Payload @{
        required_status_checks = @{ strict = $true; contexts = @('Required checks') }
        enforce_admins = $true
        required_pull_request_reviews = @{ dismiss_stale_reviews = $false; required_approving_review_count = 0; require_code_owner_reviews = $false }
        restrictions = $null
        required_conversation_resolution = $true
        allow_force_pushes = $false
        allow_deletions = $false
    }
}
Write-Output 'Configured dev/main protection, production environment, Azure OIDC and resource-scoped deployment permissions.'
