import { platformConfigToken } from '@jagveerllc/platform/config';
import type { AiModel } from '@jagveerllc/platform/shell';

/** Caxadia's own part of `GET /api/config` (docs/configuration.md). */
export interface Settings {
  /** `public`: anyone can read without signing in. `private`: every page needs a signed-in person. */
  visibility: 'private' | 'public';
  /** The models Chat offers, the default first. None: Chat is off on this instance. */
  ai: { models: readonly AiModel[] };
  /** Assistants can connect through the person's account. */
  connections: boolean;
  shortPostCharacters: number;
  media: {
    maxImagesPerPost: number;
    maxImageBytes: number;
    maxAltTextCharacters: number;
    requireAltText: boolean;
  };
}

/** The configuration `GET /api/config` answered when the app started. */
export const APP_CONFIG = platformConfigToken<Settings>();
