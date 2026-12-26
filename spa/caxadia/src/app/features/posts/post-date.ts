import { Pipe, type PipeTransform } from '@angular/core';
import { formatDate, formatRelativeTime, type DateValue } from '@jagveerllc/platform/i18n';

const DAY_MS = 86_400_000;

/**
 * `{{ createdAt | postDate }}`: "5 minutes ago" for a day, then "Aug 3", and "Aug 3, 2025" once it was another year. The
 * full time goes in the element's `title`.
 */
@Pipe({ name: 'postDate' })
export class PostDatePipe implements PipeTransform {
  transform(value: DateValue, now: number = Date.now()): string {
    if (!value) return '';
    if (now - new Date(value).getTime() < DAY_MS) return formatRelativeTime(value, now);
    const sameYear = year(value) === year(now);
    return formatDate(value, sameYear ? 'monthDay' : 'date');
  }
}

/** The year in the instance's time zone. */
const year = (value: DateValue) => formatDate(value, { year: 'numeric' });

/** A date as a `datetime-local` input's value: local time to the minute. */
export function localInput(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}T${pad(
    date.getHours()
  )}:${pad(date.getMinutes())}`;
}
