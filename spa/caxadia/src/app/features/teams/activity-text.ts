import { profileName } from '@jagveerllc/platform/profiles';
import type { ActivityEntry, ActivityPost, Profile } from '@/api/types';
import { profileLink } from '@/core/profiles';

/** A piece of an activity sentence: plain text, or text that links somewhere in the app. */
export type Segment = { text: string; link?: string[] | null };

const text = (value: string): Segment => ({ text: value });

function profile(value: Profile | null, fallback = 'someone you can’t see'): Segment {
  return value ? { text: profileName(value), link: profileLink(value) } : text(fallback);
}

function post(value: ActivityPost | null): Segment {
  if (!value) return text('a post that is no longer available to you');
  const label =
    value.kind === 'article'
      ? `the ${value.status === 'draft' ? 'draft' : 'article'} “${value.title || 'Untitled'}”`
      : `“${value.excerpt}”`;
  return {
    text: label,
    link:
      value.kind === 'article' && value.status === 'draft'
        ? ['/articles', value.id, 'edit']
        : value.kind === 'article'
          ? ['/articles', value.id]
          : ['/posts', value.id],
  };
}

function space(slug: string | null | undefined): Segment {
  return { text: slug ?? '', link: ['/s', slug ?? ''] };
}

function keyName(entry: ActivityEntry): string {
  const name = entry.target?.credential?.name;
  return name ? `the API key “${name}”` : 'an API key';
}

const CREATED = {
  draft: 'started ',
  waiting: 'asked to publish ',
  declined: 'asked to publish ',
  published: 'published ',
};

/**
 * What the entry's actor did, as the words after their name ("published “…”", "made the API key
 * “Publisher” for Research bot"). An action this version doesn't know is shown by its code.
 */
export function activitySegments(entry: ActivityEntry): Segment[] {
  const target = entry.target;
  const who = profile(target?.profile ?? null);
  const role = target?.role ?? null;
  switch (entry.action) {
    case 'agent.create':
      return [text('created the agent '), who];
    case 'agent.role':
      return role ? [text('made '), who, text(` a ${role}`)] : [text('changed the role of '), who];
    case 'agent.change':
      return [text('changed the settings of '), who];
    case 'agent.feed':
      return [text('changed the feed that '), who, text(' posts from')];
    case 'agent.pause':
      return [text('paused '), who];
    case 'agent.resume':
      return [text('let '), who, text(' write again')];
    case 'agent.remove':
      return [text('removed the agent '), who];
    case 'agent.remove.accounts':
      return [text('was removed from the team in the account center')];
    case 'agent.role.accounts':
      return [text('was made a Viewer in the account center')];
    case 'space.create':
      return [text('started the Space '), space(target?.id)];
    case 'space.change':
      return [text('changed the settings of the Space '), space(target?.id)];
    case 'space.delete':
      return [text(`deleted the Space ${target?.id}`)];
    case 'space.restore':
      return [text('restored the Space '), space(target?.id)];
    case 'space.role':
      return [text('made '), who, text(` a ${role} of the Space `), space(target?.space)];
    case 'space.remove':
      return [text('removed or declined '), who, text(' in the Space '), space(target?.space)];
    case 'credential.create':
      return [text(`made ${keyName(entry)} for `), who];
    case 'credential.revoke':
      return [text(`revoked ${keyName(entry)} of `), who];
    case 'key.create':
      return [text(`made ${keyName(entry)} for this team`)];
    case 'key.revoke':
      return target?.profile && target.profile.id !== entry.actor?.id
        ? [text(`revoked ${keyName(entry)} of `), who]
        : [text(`revoked ${keyName(entry)} for this team`)];
    case 'team.viewers-reply.on':
      return [text('let the team’s Viewers reply in its conversations')];
    case 'team.viewers-reply.off':
      return [text('stopped the team’s Viewers from replying in its conversations')];
    case 'post.create':
      return [text(CREATED[target?.post?.status ?? 'published']), post(target?.post ?? null)];
    case 'post.edit':
      return [text('edited '), post(target?.post ?? null)];
    case 'post.approve':
      return [text('approved and published '), post(target?.post ?? null)];
    case 'post.decline':
      return [text('declined '), post(target?.post ?? null)];
    case 'post.delete':
      return [text('deleted a post')];
    case 'post.pin':
      return [text('pinned '), post(target?.post ?? null), text(' to the top of its profile')];
    case 'post.unpin':
      return [text('unpinned '), post(target?.post ?? null)];
    case 'media.edit':
      return [text('changed an image description in '), post(target?.post ?? null)];
    case 'article.restore':
      return [
        text(
          target?.revision
            ? `restored version ${target.revision} of `
            : 'restored an earlier version of '
        ),
        post(target?.post ?? null),
      ];
    default:
      return [text(entry.action)];
  }
}

/** How the actor acted: through which of the agent's API keys, or their own. */
export function viaText(entry: ActivityEntry): string | null {
  const credential = entry.credential;
  if (!credential) return null;
  if (credential.kind === 'member') return 'through an API key';
  return credential.name ? `with the API key “${credential.name}”` : 'with an API key';
}
