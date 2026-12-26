import { Component, input, output } from '@angular/core';
import { Icon } from './icon';

/** A search field. Enter sends its trimmed words, and so does clearing it. */
@Component({
  selector: 'app-search-box',
  imports: [Icon],
  template: `<form class="search-box" role="search" (submit)="send($event, field.value)">
    <label class="sr-only" [attr.for]="fieldId()">{{ label() }}</label>
    <app-icon name="search" />
    <input
      #field
      [id]="fieldId()"
      type="search"
      class="input pl-9"
      [placeholder]="label()"
      autocomplete="off"
      maxlength="100"
      [value]="words()"
      (search)="send($event, field.value)"
    />
  </form>`,
})
export class SearchBox {
  readonly fieldId = input.required<string>();
  readonly label = input.required<string>();
  /** The words searched for now. The same words aren't sent again. */
  readonly words = input('');
  readonly searched = output<string>();

  protected send(event: Event, value: string): void {
    event.preventDefault();
    const words = value.trim();
    if (words !== this.words()) this.searched.emit(words);
  }
}
