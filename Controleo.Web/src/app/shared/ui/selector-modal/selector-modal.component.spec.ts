import { TestBed } from '@angular/core/testing';
import { SelectorModalComponent } from './selector-modal.component';

describe('SelectorModalComponent', () => {
  it('opens a named native dialog and restores focus after selection', () => {
    const trigger = document.createElement('button');
    document.body.appendChild(trigger);
    const fixture = TestBed.createComponent(SelectorModalComponent);
    try {
      trigger.focus();
      fixture.componentRef.setInput('options', ['Hogar']);
      fixture.componentRef.setInput('title', 'Categoría');
      fixture.componentRef.setInput('isOpen', true);
      fixture.detectChanges();
      const dialog = fixture.nativeElement.querySelector('dialog') as HTMLDialogElement;
      expect(dialog.open).toBeTrue();
      expect(dialog.getAttribute('aria-label')).toBe('Categoría');
      const selected = spyOn(fixture.componentInstance.choose, 'emit');
      dialog.querySelector<HTMLButtonElement>('.selector-option')!.click();
      expect(selected).toHaveBeenCalledOnceWith('Hogar');
      fixture.componentRef.setInput('isOpen', false);
      fixture.detectChanges();
      expect(document.activeElement).toBe(trigger);
    } finally {
      fixture.destroy();
      trigger.remove();
    }
  });
});
