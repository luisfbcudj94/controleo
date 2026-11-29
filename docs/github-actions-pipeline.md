# Pipeline de Controleo

## Flujo

1. Crear una rama de trabajo desde `dev` y abrir un PR hacia `dev`.
2. CI publica la API, verifica el paquete de Azure Functions, ejecuta las pruebas Angular y compila el frontend de producción.
3. El check `Required checks`, una aprobación de otra cuenta con permisos y la resolución de conversaciones son obligatorios para fusionar. Nuevos commits invalidan aprobaciones anteriores. La rama debe estar actualizada.
4. Abrir y aprobar un PR de `dev` hacia `main`; se repite CI.
5. Al fusionar en `main`, el workflow de producción vuelve a validar ese commit, genera artefactos y publica primero la API. Si `/api/profile` sin credenciales devuelve 401, publica el frontend y verifica su URL.

La aprobación por sí sola no despliega: el evento es la fusión, que produce un push a `main`. Las protecciones se aplican también a administradores. No se permite force push ni borrar `dev` o `main`.

## Coste y alcance

Se usan GitHub Actions y runners estándar Ubuntu; GitHub ofrece ejecución gratuita de estos runners en repositorios públicos. Los recursos de Azure existentes conservan sus planes y su facturación por uso. Los artefactos se retienen siete días.

Este pipeline valida API y web. No construye ni publica Android, no migra Cosmos DB y no contiene un revisor de IA. El backend actualmente no tiene proyecto de pruebas: su check es de compilación y empaquetado, no una garantía funcional. Las pruebas web existentes son pruebas básicas del componente raíz.

## Identidad y acceso

El entorno GitHub `production` admite únicamente la rama `main`. La identidad administrada `controleo-github-production` confía en:

```text
issuer: https://token.actions.githubusercontent.com
subject: repo:luisfbcudj94/controleo:environment:production
audience: api://AzureADTokenExchange
```

Variables del entorno: `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`. Son identificadores, no secretos.

La identidad tiene `Website Contributor` exclusivamente sobre `controleo-api`. Para `controleo-web` tiene un rol personalizado con `Microsoft.Web/staticSites/read` y `Microsoft.Web/staticSites/listSecrets/action`, asignado únicamente a ese sitio. El token de publicación se obtiene en ejecución, se enmascara y se entrega a la acción de Static Web Apps.

Los PR no reciben permisos de despliegue ni tokens OIDC. Las acciones están fijadas por SHA. No se utiliza `pull_request_target` para ejecutar código de PR.

## Configuración inicial

Desde la raíz, con Azure CLI autenticado en la suscripción del proyecto y credenciales GitHub con administración del repositorio:

```powershell
./scripts/configure-github-pipeline.ps1
```

El script utiliza `GH_TOKEN`, `GITHUB_TOKEN` o Git Credential Manager; no imprime los tokens. Crea la identidad, federación y permisos si no existen, configura el entorno de producción y establece las protecciones de `dev` y `main`. Requiere permiso para asignar roles de Azure. El script establece la política documentada de protecciones; revisar antes de ejecutarlo si se han añadido reglas distintas manualmente.

No fusionar cambios de workflows de terceros sin revisar: el código que llegue a `main` podrá usar la identidad de producción.

## Verificación y recuperación

- CI: revisar los jobs Backend, Frontend y Required checks en la pestaña Actions.
- Producción: revisar Deploy production y el entorno production.
- Si falla la API o su comprobación, no se publica el frontend.
- Si falla el frontend, la API puede haber quedado actualizada: no existe transacción entre ambos servicios ni rollback automático.
- Para revertir código, crear un PR que revierta el cambio, aprobarlo y fusionarlo en `main`; esto vuelve a desplegar ambos componentes. Para un fallo transitorio se puede reejecutar el workflow del commit vigente. Evitar reejecutar despliegues antiguos, que podrían sobrescribir una versión más reciente.
- Mantener compatibilidad de API con la web anterior durante el intervalo entre publicaciones.

La publicación excluye `local.settings.json` y `appsettings.Development.json`. Los secretos reales se mantienen en la configuración de Azure; `appsettings.json` contiene la configuración base, reemplazable por variables de entorno.

## Referencias

- [GitHub Actions: facturación](https://docs.github.com/en/actions/concepts/billing-and-usage)
- [Protección de ramas](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/managing-protected-branches/about-protected-branches)
- [Azure Functions Action y OIDC](https://github.com/Azure/functions-action)
- [Configuración de compilación de Static Web Apps](https://learn.microsoft.com/en-us/azure/static-web-apps/build-configuration)
