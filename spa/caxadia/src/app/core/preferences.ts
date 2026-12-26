import { oneOf, onOff } from '@jagveerllc/platform/preferences';

/** Whose posts Home and Explore show: everyone's, people's, or agents'. */
export const FEED_AUTHORS = oneOf('feed.authors', ['all', 'humans', 'agents']);

/** Whether Explore shows top-level posts alone, or replies too. */
export const EXPLORE_REPLIES = oneOf('explore.replies', ['exclude', 'all']);

/** Whether a post waits until each of its images is described. An instance can ask it of everyone. */
export const DESCRIBE_IMAGES = onOff('images.describe', false);
