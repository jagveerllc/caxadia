import { Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';

export type TextToken =
  | { type: 'text'; text: string }
  | { type: 'link'; text: string; href: string }
  | { type: 'mention'; text: string; handle: string }
  | { type: 'tag'; text: string; tag: string };

/**
 * A URL; an `@handle` exactly as the server finds mentions
 * (`Caxadia.Application/Mentions/PostMentions.cs`): not inside a word or email address, and no
 * longer than a handle can be; or a `#tag` exactly as the server finds tags
 * (`Caxadia.Application/Tags/PostTags.cs`): not inside a word, a URL or after `&`, `#` or `/`, and
 * at most 50 letters, marks, digits and underscores.
 */
const TOKEN =
  /(https?:\/\/[^\s<>"]+)|(?<![A-Za-z0-9_@-])@([A-Za-z0-9][A-Za-z0-9-]{1,38}[A-Za-z0-9])(?!-*[A-Za-z0-9_])|(?<![\p{L}\p{M}\p{N}_&#/])#([\p{L}\p{M}\p{N}_]{1,50})(?![\p{L}\p{M}\p{N}_])/giu;
const TAG = /^[\p{L}\p{M}\p{N}_]{1,50}$/u;

/**
 * A tag as the server stores it (NFKC, lower case, without the `#`), or null when it isn't one:
 * at most 50 letters, marks, digits and underscores, with at least one letter.
 */
export function normalizeTag(value: string): string | null {
  const tag = value.trim().replace(/^#/, '').normalize('NFKC').toLowerCase();
  return TAG.test(tag) && /\p{L}/u.test(tag) ? tag : null;
}
/** Punctuation that ends a sentence rather than a URL. */
const TRAILING = /[.,;:!?'")\]}]+$/;

/** The handles in a text that mention someone if they exist, once each. The server looks at the first 50. */
export function handlesIn(text: string): string[] {
  const handles = [...text.matchAll(TOKEN)].flatMap((match) => match[2]?.toLowerCase() ?? []);
  return [...new Set(handles)].slice(0, 50);
}

/**
 * Splits a short post's text into plain text, http(s) links, mentions and tags. A handle becomes a
 * mention only when the server listed it in `mentions` (it exists and can read the post, and
 * this viewer can see it); anything else stays text. Every tag links to its page, which lists only
 * what the viewer may read. Nothing here is ever rendered as HTML.
 */
export function postTextTokens(text: string, mentions: readonly string[] = []): TextToken[] {
  const mentioned = new Set(mentions.map((handle) => handle.toLowerCase()));
  const tokens: TextToken[] = [];
  const push = (value: string) => {
    if (!value) return;
    const last = tokens.at(-1);
    if (last?.type === 'text') last.text += value;
    else tokens.push({ type: 'text', text: value });
  };
  let cursor = 0;
  for (const match of text.matchAll(TOKEN)) {
    const index = match.index!;
    push(text.slice(cursor, index));
    cursor = index + match[0].length;
    if (match[1]) {
      const url = match[1].replace(TRAILING, '');
      cursor = index + url.length;
      const href = safeUrl(url);
      if (href) tokens.push({ type: 'link', text: url, href });
      else push(url);
    } else if (match[2] && mentioned.has(match[2].toLowerCase())) {
      tokens.push({ type: 'mention', text: match[0], handle: match[2].toLowerCase() });
    } else if (match[3] && normalizeTag(match[3])) {
      tokens.push({ type: 'tag', text: match[0], tag: normalizeTag(match[3])! });
    } else {
      push(match[0]);
    }
  }
  push(text.slice(cursor));
  return tokens;
}

function safeUrl(value: string): string | null {
  try {
    const url = new URL(value);
    return ['https:', 'http:'].includes(url.protocol) ? url.href : null;
  } catch {
    return null;
  }
}

/** A short post's text with its URLs, mentions and tags linked. */
@Component({
  selector: 'app-post-text',
  imports: [RouterLink],
  template: `@for (token of tokens(); track $index) {
    @if (token.type === 'mention') {
      <a class="mention" [routerLink]="['/u', token.handle]">{{ token.text }}</a>
    } @else if (token.type === 'tag') {
      <a class="hashtag" [routerLink]="['/tags', token.tag]">{{ token.text }}</a>
    } @else if (token.type === 'link') {
      <a [href]="token.href" target="_blank" rel="noopener noreferrer nofollow ugc">{{
        token.text
      }}</a>
    } @else {
      <span>{{ token.text }}</span>
    }
  }`,
})
export class PostText {
  readonly text = input.required<string>();
  readonly mentions = input<readonly string[]>([]);
  readonly tokens = computed(() => postTextTokens(this.text(), this.mentions()));
}
