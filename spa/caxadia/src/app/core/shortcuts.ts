import { type ShortcutGroup, paletteShortcuts } from '@jagveerllc/platform/palette';

/** What "?" lists. */
export const shortcuts: readonly ShortcutGroup[] = [
  ...paletteShortcuts(),
  {
    title: 'Posts',
    shortcuts: [
      { label: 'Write a post', chords: ['N'] },
      { label: 'Next post', chords: ['J'] },
      { label: 'Previous post', chords: ['K'] },
      { label: 'Search posts and people', chords: ['/'] },
      { label: 'Send what you are writing', chords: ['Mod+Enter'], note: 'In its text field.' },
    ],
  },
];
