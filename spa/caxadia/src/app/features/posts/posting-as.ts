import type { ProfileSummary } from '@jagveerllc/platform/profiles';
import type { Me, Workspace } from '@/api/types';
import { fullName } from '@/core/profiles';

/** The profile a workspace publishes as: the person themselves, or the team's shared profile. */
export function postingAs(workspace: Workspace, me: ProfileSummary): ProfileSummary {
  const { externalId, name, slug } = workspace;
  return workspace.kind === 'Personal'
    ? me
    : { id: externalId, kind: 'team', handle: slug, name, picture: null };
}

/** Who a post will be from, in one line. */
export function postingAsLabel(workspace: Workspace, me: ProfileSummary): string {
  return fullName(postingAs(workspace, me));
}

/**
 * Whether this person writes under their own name in a team's own (team-only) conversations: whoever
 * publishes as the team does, and its Viewers reply where the team lets them.
 */
export function speaksIn(team: Workspace, reply: boolean): boolean {
  return (
    team.canPublish ||
    (reply && team.role === 'Viewer' && team.viewersCanReply && team.entitlements.included)
  );
}

/**
 * Why this person can't publish as a workspace, or null when they can. `conversation`: why they
 * can't write in the team's own conversations either, once that is known.
 */
export function publishRefusal(
  workspace: Workspace | null,
  me: Me,
  conversation = false
): string | null {
  if (me.profile.suspended) return 'Your account is suspended, so you can’t publish.';
  if (!workspace) return 'Only members of this team can post here.';
  if (!conversation && workspace.canPublish) return null;
  if (!workspace.entitlements.included) return `${workspace.name} doesn’t include publishing here.`;
  if (workspace.role === 'Viewer')
    return conversation
      ? `You’re a Viewer in ${workspace.name}, so you can read its conversations but not write in them.`
      : `You’re a Viewer in ${workspace.name}, so you can read but not publish as the team.`;
  return `Nobody can publish as ${workspace.name} right now.`;
}
