import { Component, effect, ElementRef, inject, viewChild } from '@angular/core';
import { AppUpdate } from './app-update';

@Component({
  selector: 'fcm-app-update-prompt',
  templateUrl: './app-update-prompt.html',
  styleUrl: './app-update-prompt.css',
})
export class AppUpdatePrompt {
  readonly update = inject(AppUpdate);
  private readonly dialog = viewChild<ElementRef<HTMLDialogElement>>('prompt');

  constructor() {
    effect(() => {
      const dialog = this.dialog()?.nativeElement;
      if (!dialog) return;
      if (this.update.dialogOpen() && !dialog.open) dialog.showModal();
      else if (!this.update.dialogOpen() && dialog.open) dialog.close();
    });
  }

  later(event?: Event) {
    event?.preventDefault();
    this.update.dismiss();
  }
}
