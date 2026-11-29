import { AfterViewInit, Directive, ElementRef, OnDestroy } from '@angular/core';

@Directive({ selector: 'dialog[appModal]' })
export class ModalDialogDirective implements AfterViewInit, OnDestroy {
  private trigger: HTMLElement | null = null;

  constructor(private readonly dialog: ElementRef<HTMLDialogElement>) {}

  ngAfterViewInit(): void {
    this.trigger = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    this.dialog.nativeElement.showModal();
  }

  ngOnDestroy(): void {
    this.dialog.nativeElement.close();
    this.trigger?.focus();
  }
}
