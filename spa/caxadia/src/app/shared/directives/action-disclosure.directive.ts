import { Directive, ElementRef, OnDestroy, inject } from '@angular/core';

/** Native disclosure for the actions on a post or profile. Only the open one needs page listeners. */
@Directive({
  selector: 'details[appActionDisclosure]',
  host: {
    '(toggle)': 'toggle()',
    '(keydown.escape)': 'dismiss()',
    '(click)': 'choose($event)',
  },
})
export class ActionDisclosureDirective implements OnDestroy {
  private readonly element = inject<ElementRef<HTMLDetailsElement>>(ElementRef).nativeElement;
  private listeners?: AbortController;

  toggle(): void {
    this.listeners?.abort();
    const doc = this.element.ownerDocument;
    const win = doc.defaultView;
    if (!this.element.open || !win) return;

    const panel = this.element.querySelector<HTMLElement>('.menu-panel')!;
    const trigger = this.element.querySelector('summary')!.getBoundingClientRect();
    const top = doc.querySelector('.appbar')?.getBoundingClientRect().bottom ?? 0;
    const gap = 6;
    const above = trigger.top - top - 2 * gap;
    const below = win.innerHeight - trigger.bottom - 2 * gap;
    const upward = panel.scrollHeight + 2 > below && above > below;
    panel.style.maxHeight = Math.max(0, upward ? above : below) + 'px';
    panel.style.top =
      (upward ? trigger.top - panel.offsetHeight - gap : trigger.bottom + gap) + 'px';
    panel.style.left = Math.max(gap, trigger.right - panel.offsetWidth) + 'px';

    this.listeners = new AbortController();
    const options = { signal: this.listeners.signal };
    const close = () => {
      this.element.open = false;
    };
    const outside = (event: Event) => {
      if (!this.element.contains(event.target as Node)) close();
    };
    doc.addEventListener('click', outside, options);
    doc.addEventListener('focusin', outside, options);
    // The event of a scroll that ended just before the menu opened still arrives.
    const { scrollX, scrollY } = win;
    const scrolled = () => {
      if (win.scrollX !== scrollX || win.scrollY !== scrollY) close();
    };
    win.addEventListener('scroll', scrolled, options);
    win.addEventListener('resize', close, options);
  }

  choose(event: MouseEvent): void {
    if ((event.target as Element).closest('button, a')) this.dismiss();
  }

  dismiss(): void {
    this.element.open = false;
    this.element.querySelector('summary')?.focus({ preventScroll: true });
  }

  ngOnDestroy(): void {
    this.listeners?.abort();
  }
}
