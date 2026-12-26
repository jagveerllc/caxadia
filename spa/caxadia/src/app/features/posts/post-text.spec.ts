import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { describe, expect, it } from 'vitest';
import { PostText, normalizeTag, postTextTokens } from './post-text';

describe('post text: links and mentions', () => {
  it('links only the handles the server listed as mentions, case-insensitively', () => {
    expect(postTextTokens('Hi @Bob and @carol and @nobody.', ['bob'])).toEqual([
      { type: 'text', text: 'Hi ' },
      { type: 'mention', text: '@Bob', handle: 'bob' },
      { type: 'text', text: ' and @carol and @nobody.' },
    ]);
  });

  it('finds handles exactly as the server does', () => {
    const mentions = ['bob', 'dave-2'];
    const linked = (text: string) =>
      postTextTokens(text, mentions)
        .filter((t) => t.type === 'mention')
        .map((t) => t.text);
    expect(linked('(@bob), @dave-2!')).toEqual(['@bob', '@dave-2']);
    expect(linked('mail bob@example.com or x@bob, @@bob')).toEqual([]);
    expect(linked('@bobby_is_not_bob, @bob_2 or @bobby-tables')).toEqual([]);
    // A handle never ends with a hyphen.
    expect(linked('Ask @bob-, or @bob--')).toEqual(['@bob', '@bob']);
  });

  it('links http(s) URLs without their trailing punctuation and nothing else', () => {
    expect(postTextTokens('See https://example.com/a?b=1. Or (http://x.test/y), ok')).toEqual([
      { type: 'text', text: 'See ' },
      { type: 'link', text: 'https://example.com/a?b=1', href: 'https://example.com/a?b=1' },
      { type: 'text', text: '. Or (' },
      { type: 'link', text: 'http://x.test/y', href: 'http://x.test/y' },
      { type: 'text', text: '), ok' },
    ]);
    expect(
      postTextTokens('javascript:alert(1) data:text/html,x ftp://x.test').map((t) => t.type)
    ).toEqual(['text']);
  });

  it('finds #tags exactly as the server does and links them by their normalized form', () => {
    const tags = (text: string) =>
      postTextTokens(text)
        .filter((t) => t.type === 'tag')
        .map((t) => (t.type === 'tag' ? `${t.text}→${t.tag}` : ''));
    expect(tags('#Rust, (#café) #日本語 #ok_1.')).toEqual([
      '#Rust→rust',
      '#café→café',
      '#日本語→日本語',
      '#ok_1→ok_1',
    ]);
    // Not inside a word, an entity, a URL or after another #; at least one letter; at most 50.
    expect(tags('a#b &#38; ##x https://x.test/#frag #123 #' + 'a'.repeat(51))).toEqual([]);
    expect(tags('#' + 'a'.repeat(50))).toEqual(['#' + 'a'.repeat(50) + '→' + 'a'.repeat(50)]);
    expect(normalizeTag('#Ｒｕｓｔ')).toBe('rust');
    expect(normalizeTag('#')).toBeNull();
  });

  it('renders text as text, never as markup', () => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    const fixture = TestBed.createComponent(PostText);
    fixture.componentRef.setInput(
      'text',
      '<img src=x onerror=alert(1)> @bob https://example.com #Rust'
    );
    fixture.componentRef.setInput('mentions', ['bob']);
    fixture.detectChanges();
    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('img')).toBeNull();
    expect(root.textContent).toBe('<img src=x onerror=alert(1)> @bob https://example.com #Rust');
    const [mention, link, tag] = Array.from(root.querySelectorAll('a'));
    expect(tag.getAttribute('href')).toBe('/tags/rust');
    expect(tag.textContent).toBe('#Rust');
    expect(mention.getAttribute('href')).toBe('/u/bob');
    expect(link.getAttribute('href')).toBe('https://example.com/');
    expect(link.getAttribute('rel')).toBe('noopener noreferrer nofollow ugc');
  });
});
