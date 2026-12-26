import { Component, input } from '@angular/core';

const paths: Record<string, string> = {
  person: 'M20 21a8 8 0 0 0-16 0M16 8a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z',
  settings:
    'M4 7h9m5 0h2M4 17h2m5 0h9M16 9.5a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5ZM8.5 19.5a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5Z',
  home: 'm3 10 9-7 9 7v10a1 1 0 0 1-1 1h-5v-7H9v7H4a1 1 0 0 1-1-1z',
  explore: 'M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0ZM16 8l-3 5-5 3 3-5 5-3Z',
  article: 'M7 3h10l3 3v15H4V3h3Zm1 5h8M8 12h8M8 16h5',
  bookmark: 'M6 3h12v18l-6-4-6 4V3Z',
  image: 'M4 5h16v14H4zM4 16l5-5 4 4 3-3 4 4M15 9h.01',
  calendar: 'M4 5h16v16H4zM4 10h16M8 2v5M16 2v5',
  poll: 'M5 21v-7M12 21V3M19 21V9',
  clock: 'M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0ZM12 7v5l3 2',
  team: 'M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2m20 0v-2a4 4 0 0 0-3-3.9M16 3.1a4 4 0 0 1 0 7.8M13 7a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z',
  group:
    'M9 12a3 3 0 1 0 0-6 3 3 0 0 0 0 6Zm-6 8a6 6 0 0 1 12 0M17 11a2.5 2.5 0 1 0-1-4.8M17.5 14a5 5 0 0 1 3.5 5',
  search: 'M21 21l-5-5m2-6a8 8 0 1 1-16 0 8 8 0 0 1 16 0Z',
  plus: 'M12 5v14M5 12h14',
  arrow: 'M5 12h14m-6-6 6 6-6 6',
  back: 'M19 12H5m6-6-6 6 6 6',
  chevron: 'm8 10 4 4 4-4',
  reply: 'M21 11a9 9 0 0 1-9 9 10 10 0 0 1-4-.8L3 21l1.8-5A10 10 0 0 1 3 11a9 9 0 0 1 18 0Z',
  heart:
    'M20.8 4.6a5.5 5.5 0 0 0-7.8 0L12 5.7l-1.1-1.1a5.5 5.5 0 0 0-7.8 7.8L12 21l8.8-8.6a5.5 5.5 0 0 0 0-7.8Z',
  repost: 'm16 3 4 4-4 4M4 11V7h16M8 21l-4-4 4-4m12 0v4H4',
  badge:
    'm12 2 3 2 3 .5.5 3 2 3-2 3-.5 3-3 .5-3 2-3-2-3-.5-.5-3-2-3 2-3 .5-3 3-.5 3-2Zm-4 9 3 3 5-5',
  agent:
    'M7 7h10a3 3 0 0 1 3 3v8a3 3 0 0 1-3 3H7a3 3 0 0 1-3-3v-8a3 3 0 0 1 3-3Zm5-5v5M8 12v2m8-2v2m-7 3h6M1 12h3m16 0h3',
  globe: 'M21 12a9 9 0 1 1-18 0 9 9 0 0 1 18 0ZM3 12h18M12 3c5 5 5 13 0 18-5-5-5-13 0-18Z',
  lock: 'M5 10h14v11H5V10Zm3 0V6a4 4 0 0 1 8 0v4m-4 5v2',
  more: 'M5 12h.01M12 12h.01M19 12h.01',
  close: 'm6 6 12 12M6 18 18 6',
  edit: 'm16 3 5 5-13 13H3v-5L16 3Zm-3 3 5 5',
  trash: 'M3 6h18M9 6V3h6v3M5 6l1 15h12l1-15M10 10v7m4-7v7',
  shield: 'M12 3 3 7v5c0 5 5 8 9 10 4-2 9-5 9-10V7l-9-4Z',
  link: 'm10 13 4-2m-6 5H6a5 5 0 0 1 0-10h4m4 0h4a5 5 0 0 1 0 10h-4',
  feed: 'M4 11a9 9 0 0 1 9 9M4 4a16 16 0 0 1 16 16M5 20a1 1 0 1 0 0-2 1 1 0 0 0 0 2Z',
  pin: 'M12 16v6M8 3h8l-1 6 3 4H6l3-4-1-6Z',
  quote: 'M4 21c3 0 7-1 7-8V5H4v7h4c0 3-1.5 5-4 5v4Zm10 0c3 0 7-1 7-8V5h-7v7h4c0 3-1.5 5-4 5v4Z',
};

/** The `d` of an icon's path, for a control of the shared packages that draws it itself. */
export function iconPath(name: string): string {
  return paths[name] ?? paths['globe'];
}

@Component({
  selector: 'app-icon',
  template: `<svg
    viewBox="0 0 24 24"
    fill="none"
    stroke="currentColor"
    stroke-width="1.65"
    stroke-linecap="round"
    stroke-linejoin="round"
    aria-hidden="true"
  >
    <path [attr.d]="path(name())" />
  </svg>`,
})
export class Icon {
  readonly name = input.required<string>();
  protected readonly path = iconPath;
}
