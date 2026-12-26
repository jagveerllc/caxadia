/** Puts the focus on a post, at the link that opens it. */
export function focusPost(card?: Element | null): void {
  card?.scrollIntoView?.({ block: 'start' });
  card?.querySelector<HTMLElement>('a.post-date')?.focus({ preventScroll: true });
}

/** Goes to the page's next or previous post: from the one that has the focus, or else to the first one in sight. */
export function stepPosts(by: 1 | -1): void {
  const cards = [...document.querySelectorAll('.post-card')];
  const at = cards.findIndex((card) => card.contains(document.activeElement));
  focusPost(at < 0 ? cards.find((card) => card.getBoundingClientRect().top >= 0) : cards[at + by]);
}
