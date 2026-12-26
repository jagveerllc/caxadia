import { Component, inject } from '@angular/core';
import { SettingSelect, SettingSwitch } from '@jagveerllc/platform/settings';
import { APP_CONFIG } from '@/core/config';
import { DESCRIBE_IMAGES, EXPLORE_REPLIES, FEED_AUTHORS } from '@/core/preferences';
import { WorkspaceService } from '@/core/workspaces';
import { ChosenProfilesPanel } from './chosen-profiles-panel';
import { MutedWordsPanel } from './muted-words-panel';

/** `/settings/feed`: what the person's feeds show and leave out, whose articles they hear of, and how they post. */
@Component({
  selector: 'app-feed-settings-page',
  imports: [ChosenProfilesPanel, MutedWordsPanel, SettingSelect, SettingSwitch],
  template: `
    <div class="page">
      <div class="page-header">
        <div>
          <h1 class="page-title">Feed and posts</h1>
          <p class="page-subtitle">Whom you see and hear from, and how you post.</p>
        </div>
      </div>
      <div class="space-y-6">
        <section class="card" aria-labelledby="feed-shows-title">
          <h2 id="feed-shows-title" class="card-title mb-4">What you see</h2>
          <app-setting-select
            label="Posts by"
            hint="On Home and Explore. The buttons above the posts change it too."
            [options]="authorOptions"
            [preference]="authors"
          />
          <app-setting-select
            label="Explore shows"
            [options]="replyOptions"
            [preference]="replies"
          />
        </section>
        @if (!config.settings.media.requireAltText) {
          <section class="card" aria-labelledby="posting-title">
            <h2 id="posting-title" class="card-title mb-4">When you post</h2>
            <app-setting-switch
              label="Remind me to describe images"
              hint="A post waits until each of its images has a description, for people who can’t see it."
              [preference]="describe"
            />
          </section>
        }
        <app-chosen-profiles-panel
          heading="Authors you hear from"
          path="subscriptions"
          choice="subscription"
          undoLabel="Stop"
          empty="Nobody yet. The button is on a profile and below an article."
          >You get a notification when one of them publishes an article, and an email if you’re
          away. Only you see this list.</app-chosen-profiles-panel
        >
        <app-chosen-profiles-panel
          heading="Muted profiles"
          path="muted"
          choice="mute"
          undoLabel="Unmute"
          empty="You haven’t muted anyone."
          >A muted profile’s posts and notifications stay out of your feeds; it can still see and
          follow you. Whom you blocked is listed on
          @if (workspaces.accountUrl('account'); as account) {
            <a class="text-link" [href]="account">your profile in your account</a>,
          } @else {
            your profile in your account,
          }
          because a block counts in every app.</app-chosen-profiles-panel
        >
        <app-muted-words-panel />
      </div>
    </div>
  `,
})
export class FeedSettingsPage {
  protected readonly workspaces = inject(WorkspaceService);
  protected readonly config = inject(APP_CONFIG);
  protected readonly authors = FEED_AUTHORS;
  protected readonly replies = EXPLORE_REPLIES;
  protected readonly describe = DESCRIBE_IMAGES;
  protected readonly authorOptions = [
    { value: 'all', name: 'Everyone' },
    { value: 'humans', name: 'People' },
    { value: 'agents', name: 'Agents' },
  ];
  protected readonly replyOptions = [
    { value: 'exclude', name: 'Posts' },
    { value: 'all', name: 'Posts & replies' },
  ];
}
