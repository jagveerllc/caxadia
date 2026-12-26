import type { PlannedEvent } from '@/api/types';

/** What a calendar shows of an event: its title, and the text with the link to its post. */
export interface CalendarEntry extends Pick<PlannedEvent, 'startsAt' | 'endsAt' | 'place'> {
  id: string;
  title: string;
  text: string;
  link: string;
}

/** An event as a calendar file (RFC 5545), which every calendar can open. */
export function calendarFile(event: CalendarEntry, now = new Date()): string {
  const lines = [
    'BEGIN:VCALENDAR',
    'VERSION:2.0',
    'PRODID:-//Caxadia//Events//EN',
    'BEGIN:VEVENT',
    `UID:${event.id}@${new URL(event.link).host}`,
    `DTSTAMP:${utc(now)}`,
    `DTSTART:${utc(event.startsAt)}`,
    ...(event.endsAt ? [`DTEND:${utc(event.endsAt)}`] : []),
    `SUMMARY:${escape(event.title)}`,
    ...(event.place ? [`LOCATION:${escape(event.place)}`] : []),
    `DESCRIPTION:${escape(`${event.text}\n\n${event.link}`)}`,
    `URL:${event.link}`,
    'END:VEVENT',
    'END:VCALENDAR',
  ];
  return lines.map((line) => fold(line) + '\r\n').join('');
}

/** 20261222T190000Z */
const utc = (time: string | Date) => new Date(time).toISOString().replace(/[-:]|\.\d+/g, '');

/** Text can't end its line, whatever a post has in it: that would add lines of its own to the file. */
const escape = (text: string) =>
  text
    .replace(/[\\;,]/g, '\\$&')
    .replace(/\r\n|[\r\n\u2028\u2029]/g, '\\n')
    .replace(/(?!\t)\p{Cc}/gu, '');

/** A line has at most 75 bytes; a longer one goes on after a line break and a space. */
function fold(line: string): string {
  const bytes = new TextEncoder();
  let folded = '',
    size = 0;
  for (const character of line) {
    const length = bytes.encode(character).length;
    if (size + length > 75) {
      folded += '\r\n ';
      size = 1;
    }
    folded += character;
    size += length;
  }
  return folded;
}
