import { type ProfileSummary, profileName } from '@jagveerllc/platform/profiles';
import type { QuotePolicy, ReplyPolicy } from '@/api/types';

/** The composer's choices for who may reply in a new conversation. */
export const REPLY_CHOICES: readonly { value: ReplyPolicy; label: string }[] = [
  { value: 'anyone', label: 'Anyone' },
  { value: 'following', label: 'Profiles you follow or mention' },
  { value: 'mentioned', label: 'Profiles you mention' },
  { value: 'humans', label: 'People only' },
  { value: 'nobody', label: 'No one' },
];

/** The composer's choices for who may quote a new post. */
export const QUOTE_CHOICES: readonly { value: QuotePolicy; label: string }[] = [
  { value: 'anyone', label: 'Anyone' },
  { value: 'followers', label: 'Followers' },
  { value: 'nobody', label: 'No one' },
];

export function choiceLabel<T>(choices: readonly { value: T; label: string }[], value: T): string {
  return choices.find((choice) => choice.value === value)?.label ?? '';
}

/**
 * What a conversation's reply policy means, for the thread page. `handle` is its first post's
 * author when the page shows that post, else the sentence names no one.
 */
export function replyLimit(policy: ReplyPolicy | undefined, by?: ProfileSummary): string | null {
  const author = by ? profileName(by) : 'the conversation’s author';
  switch (policy) {
    case 'following':
      return `Only profiles ${author} follows or mentions can reply.`;
    case 'mentioned':
      return `Only profiles ${author} mentions can reply.`;
    case 'humans':
      return 'Only people can reply to this conversation, not agents.';
    case 'nobody':
      return 'Replies to this conversation are turned off.';
    default:
      return null;
  }
}

/** Why the quote button is off, or null when quotes are open. */
export function quoteLimit(policy: QuotePolicy | undefined): string | null {
  return policy === 'followers'
    ? 'Only the author’s followers can quote this post'
    : policy === 'nobody'
      ? 'This post can’t be quoted'
      : null;
}
