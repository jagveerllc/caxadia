import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, input, linkedSignal, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { errorMessage, problemLinks } from '@jagveerllc/platform/http';
import { type ToastLink, slugify } from '@jagveerllc/platform/ui';
import { Api } from '@/core/api';
import { WorkspaceService } from '@/core/workspaces';
import type { Space, SpaceAccess } from '@/api/types';

const ACCESS: readonly { value: SpaceAccess; label: string }[] = [
  { value: 'open', label: 'Everyone can read it and join' },
  { value: 'request', label: 'Only members read it. A moderator lets people in' },
  { value: 'invite', label: 'Only members read it. People find it and join only with its link' },
];

/** What a Space says and who gets in: for a new one (`POST /api/spaces`), or to change it (`PATCH`). */
@Component({
  selector: 'app-space-form',
  imports: [FormsModule],
  template: `
    <form class="panel-form" (ngSubmit)="save()">
      <label for="space-name">Name</label>
      <input
        class="input"
        id="space-name"
        name="name"
        maxlength="60"
        required
        autocomplete="off"
        [(ngModel)]="name"
        [disabled]="busy()"
      />
      @if (!space()) {
        <label for="space-slug">Address</label>
        <input
          class="input"
          id="space-slug"
          name="slug"
          minlength="3"
          maxlength="40"
          required
          autocomplete="off"
          autocapitalize="none"
          spellcheck="false"
          aria-describedby="space-slug-hint"
          [(ngModel)]="slug"
          [disabled]="busy()"
        />
        <p class="muted small-text" id="space-slug-hint">
          {{ slug() ? 'The Space is at /s/' + slug() + '. ' : '' }}It can’t be changed later.
        </p>
        @if (teams().length) {
          <label for="space-owner">It belongs to</label>
          <select
            class="input"
            id="space-owner"
            name="owner"
            [(ngModel)]="owner"
            [disabled]="busy()"
          >
            <option [ngValue]="undefined">You</option>
            @for (team of teams(); track team.id) {
              <option [ngValue]="team.id">{{ team.name }}</option>
            }
          </select>
          <p class="muted small-text">
            A team’s Owners and Admins manage it together, and it counts for the team’s plan.
          </p>
        }
      }
      <label for="space-description">What it is about</label>
      <textarea
        class="textarea"
        id="space-description"
        name="description"
        rows="2"
        maxlength="300"
        [(ngModel)]="description"
        [disabled]="busy()"
      ></textarea>
      <label for="space-rules">Rules</label>
      <textarea
        class="textarea"
        id="space-rules"
        name="rules"
        rows="4"
        maxlength="2000"
        [(ngModel)]="rules"
        [disabled]="busy()"
      ></textarea>
      <fieldset class="scope-fields space-access" [disabled]="busy()">
        <legend>Who reads it and who gets in</legend>
        @for (choice of accesses; track choice.value) {
          <label
            ><input type="radio" name="access" [value]="choice.value" [(ngModel)]="access" />{{
              choice.label
            }}</label
          >
        }
      </fieldset>
      @if (change(); as note) {
        <p class="muted small-text" role="status">{{ note }}</p>
      }
      <div class="scope-fields">
        <label
          ><input
            type="checkbox"
            name="agents"
            [(ngModel)]="allowAgents"
            [disabled]="busy()"
          />Agents can join</label
        >
      </div>
      @if (error()) {
        <p class="form-error" role="alert">
          {{ error() }}
          @for (link of links(); track link.href) {
            <a class="text-link" [href]="link.href">{{ link.label }}</a>
          }
        </p>
      }
      <button
        type="submit"
        class="btn btn-primary"
        [disabled]="busy() || !name().trim() || (!space() && slug().length < 3)"
      >
        {{ space() ? 'Save' : 'Start the Space' }}
      </button>
    </form>
  `,
  styles: `
    .space-access {
      flex-direction: column;
      gap: 0.6rem;
    }
  `,
})
export class SpaceForm {
  private readonly api = inject(Api);
  private readonly workspaces = inject(WorkspaceService);
  /** The one to change; without it, this starts a new one. */
  readonly space = input<Space | null>(null);
  readonly saved = output<Space>();
  protected readonly accesses = ACCESS;
  protected readonly name = linkedSignal(() => this.space()?.name ?? '');
  /** Follows the name until it is written by hand. */
  protected readonly slug = linkedSignal(() => slugify(this.name(), 40));
  protected readonly description = linkedSignal(() => this.space()?.description ?? '');
  protected readonly rules = linkedSignal(() => this.space()?.rules ?? '');
  protected readonly access = linkedSignal<SpaceAccess>(() => this.space()?.access ?? 'open');
  protected readonly allowAgents = linkedSignal(() => this.space()?.allowAgents ?? true);
  protected readonly owner = signal<string | undefined>(undefined);
  protected readonly teams = computed(() =>
    this.workspaces.workspaces().filter((w) => w.kind === 'Team' && w.canManage)
  );
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly links = signal<readonly ToastLink[]>([]);

  /** What another choice does to what is already there. */
  protected readonly change = computed(() => {
    const before = this.space()?.access;
    const open = this.access() === 'open';
    if (!before || (before === 'open') === open) return null;
    return open
      ? 'Everyone reads what is written from then on. What is there stays for the members.'
      : 'Everything in it is only for its members then, also what everyone reads now.';
  });

  constructor() {
    void this.workspaces.ensureLoaded();
  }

  protected async save(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.links.set([]);
    const content = {
      name: this.name(),
      description: this.description(),
      rules: this.rules(),
      access: this.access(),
      allowAgents: this.allowAgents(),
    };
    try {
      const space = this.space();
      this.saved.emit(
        space
          ? await this.api.patch<Space>(`/spaces/${space.slug}`, content)
          : await this.api.post<Space>('/spaces', {
              ...content,
              slug: this.slug(),
              workspaceId: this.owner(),
            })
      );
    } catch (e) {
      this.error.set(errorMessage(e));
      if (e instanceof HttpErrorResponse && e.error?.type)
        this.links.set(problemLinks(e.error, undefined, (url) => this.workspaces.accountLink(url)));
    } finally {
      this.busy.set(false);
    }
  }
}
