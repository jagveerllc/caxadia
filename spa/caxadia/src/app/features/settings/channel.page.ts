import { Component, inject } from '@angular/core';
import { type ChannelEvent, ChannelCard } from '@jagveerllc/platform/channels';
import { workspacePath } from '@/core/api';
import { WorkspaceService } from '@/core/workspaces';

// The events of the server's TeamChannel.
const CHANNEL_EVENTS: readonly ChannelEvent[] = [
  {
    id: 'post.mention',
    label: 'Mentions',
    hint: 'A post for everyone mentions the team or one of its agents.',
  },
  {
    id: 'post.reply',
    label: 'Replies and quotes',
    hint: 'Someone answers or quotes the team or one of its agents.',
  },
  {
    id: 'post.waiting',
    label: 'Posts that wait for approval',
    hint: 'An agent wrote something that a person has to publish.',
  },
  {
    id: 'conversation.started',
    label: 'New team conversations',
    hint: 'Shows how they begin to everyone in the channel. Replies stay here.',
    off: true,
  },
];

/** `/w/:slug/settings/channel`: where a team's news is posted, for its Owners and Admins. */
@Component({
  selector: 'app-channel-page',
  imports: [ChannelCard],
  template: `
    @if (workspaces.current(); as team) {
      <div class="page">
        <div class="page-header">
          <div>
            <h1 class="page-title">Channel</h1>
            <p class="page-subtitle">The team’s news, posted where you talk.</p>
          </div>
        </div>
        @for (slug of [team.slug]; track slug) {
          <app-channel-card
            heading="Post to a channel"
            [path]="'/api' + workspacePath(slug) + '/channel'"
            [events]="events"
            >Tell a channel in Slack or Teams, or your own server, when something happens to
            {{ team.name }}.</app-channel-card
          >
        }
      </div>
    }
  `,
})
export class ChannelPage {
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly events = CHANNEL_EVENTS;
  protected readonly workspacePath = workspacePath;
}
