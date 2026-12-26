/** What a `datetime-local` field takes for a moment: the browser and this process share a time zone. */
export const localTime = (when: Date): string =>
  new Date(when.getTime() - when.getTimezoneOffset() * 60_000).toISOString().slice(0, 16);
