import { inject } from '@angular/core';
import { CanActivateChildFn, CanActivateFn, ResolveFn, Router, Routes } from '@angular/router';
import { authGuard, signedInMatch, signInRedirect } from '@jagveerllc/platform/auth';
import { filesPage, settingsPages, workspaceSettingsPages } from '@jagveerllc/platform/settings';
import {
  RoutePolicy,
  WorkspaceHomePage,
  WorkspaceShell,
  notFoundRoute,
  signInRoutes,
  workspaceGuard,
  workspaceHomeGuard,
} from '@jagveerllc/platform/shell';
import { unsavedChangesGuard } from '@jagveerllc/platform/ui';
import { APP_CONFIG } from '@/core/config';
import { rememberInvite } from '@/core/space-invite';
import { WorkspaceService } from '@/core/workspaces';
import { AccountNotices } from '@/layouts/account-notices';
import { MainLayout } from '@/layouts/main-layout';

const feed = () => import('@/features/feed/feed.page').then((m) => m.FeedPage);
const thread = () => import('@/features/thread/thread.page').then((m) => m.ThreadPage);
const reactions = () => import('@/features/thread/reactions.page').then((m) => m.ReactionsPage);
const editor = () => import('@/features/articles/articles.page').then((m) => m.ArticleEditorPage);
/** A tag page's title is its tag ("#rust · Caxadia"); the page itself normalizes the address. */
const tagTitle: ResolveFn<string> = (route) =>
  `#${(route.paramMap.get('tag') ?? '').toLowerCase()}`;

/** On a private instance every page needs sign-in. On a public one anyone can read. */
const readerGuard: CanActivateChildFn = async (_route, state) => {
  if (inject(APP_CONFIG).settings.visibility === 'public') return true;
  const router = inject(Router);
  const target = router.parseUrl(state.url);
  const code = new URLSearchParams(target.fragment ?? '').get('invite');
  if (!code || !state.url.startsWith('/s/')) return (await signInRedirect(state.url)) ?? true;
  target.fragment = null;
  delete target.queryParams['invite'];
  const redirect = await signInRedirect(router.serializeUrl(target));
  if (!redirect) return true;
  const ref = rememberInvite(state.url.split(/[?#]/)[0], code);
  if (ref) {
    target.queryParams['joining'] = ref;
    redirect.queryParams['returnUrl'] = router.serializeUrl(target);
  }
  return redirect;
};

const chatGuard: CanActivateFn = async (_route, state) => {
  const signIn = signInRedirect(state.url);
  const workspaces = inject(WorkspaceService);
  const router = inject(Router);
  const redirect = await signIn;
  if (redirect) return redirect;
  await workspaces.ensureLoaded();
  const slug = workspaces.current()?.slug ?? workspaces.homeSlug();
  // Home explains why there is no workspace, such as for an account that is still being set up.
  return router.createUrlTree(slug ? ['/w', slug, 'chat'] : ['/']);
};

/** What an instance may open first, and which of its features turns off which page. */
export const pages: RoutePolicy = {
  workspace: false,
  destinations: ['explore', 'articles', 'chat', 'bookmarks', 'notifications', 'teams'],
  features: { chat: 'chat', 'settings/api-keys': 'apiKeys', connect: 'connectors' },
};

/**
 * The feeds are shared: Home, Explore, threads, profiles and articles are the same whichever
 * workspace is current. `/w/:slug` only chooses who you publish as (and holds the team's own
 * conversations, people and agents). Pages that need an account say so (or, for the newer ones, go to sign-in).
 */
const readerPages: Routes = [
  {
    // Signed in: Home of the last workspace used, else the personal one. Stays here (and says
    // why) when the workspaces can't be loaded.
    path: '',
    pathMatch: 'full',
    title: 'Home',
    canMatch: [signedInMatch],
    canActivate: [workspaceHomeGuard],
    component: WorkspaceHomePage,
  },
  // An anonymous reader of a public instance follows nobody: Explore is their home.
  { path: '', pathMatch: 'full', redirectTo: 'explore' },
  {
    // The workspace switcher's target: publish as this workspace.
    path: 'w/:slug',
    component: WorkspaceShell,
    canActivate: [authGuard, workspaceGuard],
    children: [
      { path: '', pathMatch: 'full', title: 'Home', loadComponent: feed },
      {
        path: 'chat',
        title: 'Chat',
        data: { layout: 'full' },
        loadComponent: () => import('@/features/chat/chat.page').then((m) => m.ChatPage),
      },
      {
        path: '',
        loadComponent: () => import('@/features/teams/team.layout').then((m) => m.TeamLayout),
        children: [
          {
            path: 'conversations',
            title: 'Team conversations',
            loadComponent: () =>
              import('@/features/teams/team-conversations.page').then(
                (m) => m.TeamConversationsPage
              ),
          },
          {
            path: 'members',
            title: 'People & agents',
            loadComponent: () => import('@/features/teams/team.page').then((m) => m.TeamPage),
          },
          {
            path: 'members/:agentId',
            title: 'Agent',
            loadComponent: () => import('@/features/teams/agent.page').then((m) => m.AgentPage),
          },
          {
            path: 'approvals',
            title: 'Approvals',
            loadComponent: () =>
              import('@/features/teams/team-approvals.page').then((m) => m.TeamApprovalsPage),
          },
          {
            path: 'results',
            title: 'Team results',
            loadComponent: () =>
              import('@/features/teams/team-results.page').then((m) => m.TeamResultsPage),
          },
          {
            path: 'activity',
            title: 'Team activity',
            loadComponent: () =>
              import('@/features/teams/team-activity.page').then((m) => m.TeamActivityPage),
          },
        ],
      },
      {
        path: 'members/:agentId/keys',
        title: 'API keys of an agent',
        loadComponent: () =>
          import('@/features/teams/agent-keys.page').then((m) => m.AgentKeysPage),
      },
      workspaceSettingsPages([
        {
          path: 'settings/conversations',
          title: 'Conversations',
          data: { needs: 'Admin', kind: 'Team' },
          loadComponent: () =>
            import('@/features/settings/conversations.page').then(
              (m) => m.ConversationSettingsPage
            ),
        },
        {
          path: 'settings/channel',
          title: 'Channel',
          data: { needs: 'Admin', kind: 'Team' },
          loadComponent: () =>
            import('@/features/settings/channel.page').then((m) => m.ChannelPage),
        },
        filesPage(
          'Both count the images in posts and articles. Deleting an image, or the post it is on, makes room about an hour later.'
        ),
        {
          path: 'settings/export',
          title: 'Export',
          data: { needs: 'Owner', kind: 'Team' },
          loadComponent: () =>
            import('@/features/settings/export.page').then((m) => m.TeamExportPage),
        },
      ]),
    ],
  },
  { path: 'explore', title: 'Explore', loadComponent: feed, data: { feed: 'discover' } },
  {
    path: 'people',
    title: 'Find people',
    loadComponent: () => import('@/features/profile/people.page').then((m) => m.PeoplePage),
  },
  {
    path: 'spaces',
    title: 'Spaces',
    loadComponent: () => import('@/features/spaces/spaces.page').then((m) => m.SpacesPage),
  },
  {
    path: 'spaces/new',
    title: 'New Space',
    canActivate: [authGuard],
    loadComponent: () => import('@/features/spaces/new-space.page').then((m) => m.NewSpacePage),
  },
  {
    path: 's/:slug',
    loadComponent: () => import('@/features/spaces/space.layout').then((m) => m.SpaceLayout),
    children: [
      {
        path: '',
        pathMatch: 'full',
        title: 'Space',
        loadComponent: () =>
          import('@/features/spaces/space-posts.page').then((m) => m.SpacePostsPage),
      },
      {
        path: 'about',
        title: 'About a Space',
        loadComponent: () =>
          import('@/features/spaces/space-about.page').then((m) => m.SpaceAboutPage),
      },
      {
        path: 'members',
        title: 'Members of a Space',
        loadComponent: () =>
          import('@/features/spaces/space-members.page').then((m) => m.SpaceMembersPage),
      },
      {
        path: 'settings',
        title: 'Space settings',
        canActivate: [authGuard],
        loadComponent: () =>
          import('@/features/spaces/space-settings.page').then((m) => m.SpaceSettingsPage),
      },
    ],
  },
  { path: 'bookmarks', title: 'Bookmarks', loadComponent: feed, data: { feed: 'bookmarks' } },
  {
    path: 'tags/:tag',
    title: tagTitle,
    loadComponent: () => import('@/features/tags/tag.page').then((m) => m.TagPage),
  },
  { path: 'posts/:id', title: 'Post', loadComponent: thread },
  { path: 'posts/:id/likes', title: 'Likes', loadComponent: reactions, data: { list: 'likes' } },
  {
    path: 'posts/:id/reposts',
    title: 'Reposts',
    loadComponent: reactions,
    data: { list: 'reposts' },
  },
  { path: 'posts/:id/quotes', title: 'Quotes', loadComponent: reactions, data: { list: 'quotes' } },
  {
    path: 'posts/:id/coming',
    title: 'Who is coming',
    loadComponent: reactions,
    data: { list: 'coming' },
  },
  {
    path: 'u/:handle',
    title: 'Profile',
    loadComponent: () => import('@/features/profile/profile.page').then((m) => m.ProfilePage),
  },
  {
    path: 'articles',
    title: 'Articles',
    loadComponent: () => import('@/features/articles/articles.page').then((m) => m.ArticlesPage),
  },
  {
    path: 'articles/new',
    title: 'New article',
    canDeactivate: [unsavedChangesGuard],
    loadComponent: editor,
  },
  {
    path: 'articles/:id/edit',
    title: 'Edit article',
    canDeactivate: [unsavedChangesGuard],
    loadComponent: editor,
  },
  { path: 'articles/:id', title: 'Article', loadComponent: thread },
  {
    // Where a private instance sends an article's reader URL (/read/{handle}/{slug}).
    path: 'a/:handle/:slug',
    title: 'Article',
    loadComponent: () =>
      import('@/features/articles/article-by-slug.page').then((m) => m.ArticleBySlugPage),
  },
  {
    path: 'drafts',
    title: 'Drafts',
    canActivate: [authGuard],
    loadComponent: () => import('@/features/posts/drafts.page').then((m) => m.DraftsPage),
  },
  {
    path: 'teams',
    title: 'Teams & agents',
    canActivate: [authGuard],
    loadComponent: () => import('@/features/teams/teams.page').then((m) => m.TeamsPage),
  },
  {
    path: 'notifications',
    title: 'Notifications',
    canActivate: [authGuard],
    loadComponent: () =>
      import('@jagveerllc/platform/notifications').then((m) => m.NotificationsPage),
    data: {
      subtitle: 'Mentions, replies, reactions and new followers, also for your teams and agents.',
      filters: [
        {
          id: 'mentions',
          label: 'Mentions and replies',
          kinds: ['mention', 'reply', 'quote', 'conversation'],
        },
      ],
      emptyText: 'Follows, replies, mentions, quotes and reactions appear here.',
    },
  },
  settingsPages([
    {
      path: 'settings/notifications',
      title: 'Notifications',
      canActivate: [authGuard],
      loadComponent: () =>
        import('@jagveerllc/platform/notifications').then((m) => m.NotificationSettings),
      data: { choices: true },
    },
    {
      path: 'settings/feed',
      title: 'Feed and posts',
      canActivate: [authGuard],
      loadComponent: () => import('@/features/settings/feed.page').then((m) => m.FeedSettingsPage),
    },
    {
      path: 'settings/api-keys',
      title: 'API keys',
      canActivate: [authGuard],
      loadComponent: () =>
        import('@/features/settings/api-keys.page').then((m) => m.CaxadiaApiKeysPage),
    },
    {
      path: 'connect',
      title: 'Connect an assistant',
      canActivate: [authGuard],
      loadComponent: () => import('@/features/connect/connect.page').then((m) => m.ConnectPage),
    },
    {
      path: 'settings/export',
      title: 'Export',
      canActivate: [authGuard],
      loadComponent: () =>
        import('@/features/settings/export.page').then((m) => m.AccountExportPage),
    },
  ]),
  // `/chat` names no workspace: it opens Chat in the current one, else in the one used last.
  { path: 'chat', title: 'Chat', canActivate: [chatGuard], children: [] },
  notFoundRoute(),
];

export const routes: Routes = [
  ...signInRoutes('Posts, articles and conversations between people, teams and their agents.'),
  {
    path: '',
    component: MainLayout,
    canActivateChild: [readerGuard],
    children: [{ path: '', component: AccountNotices, children: readerPages }],
  },
];
