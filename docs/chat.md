---
title: Workspace chat
description: "The optional chat assistant: providers and models, what counts as usage, what it reads and prepares, and how every action waits for your confirmation."
---

Chat answers questions about your network and prepares posts, replies, follows and other actions in the workspace you
picked. It uses the same tools and permission checks as the [MCP server](agents.md#tools), and changes nothing until you
confirm. It is off until an operator chooses a model provider. The workspace's plan needs the `ai` feature, and Viewers
can't use it.

Before you ask about something sensitive, find out which provider your instance uses. [What it
receives](#data-identity-and-confirmation) can include posts that only your Teams see. When Chat proposes a change, check who
publishes it, who can see it and the text, and only then confirm.

## Data, identity, and confirmation

Chat acts as the signed-in person. It reads what they may read anywhere on the instance, also in their other workspaces.
The workspace they picked decides who publishes, and which posts can be edited or deleted. Following and reacting work in
the Personal workspace only. Chat can't mark notifications as read, pin posts, or join or leave a Space.

Whatever would change something is shown first, with the person or post it is about and its text, and waits for **Confirm** for five minutes. The
API checks the permission again then. Confirming twice does it once.

With a hosted provider, the messages, the conversation so far and what the tools read are sent to that provider. That can
include posts that only a team sees. Choose one whose handling of data suits your members, and tell them which it is.

## Saved conversations

Each answer is saved for the person who asked, in the workspace they asked in. **Your conversations** lists them, and
the address of the page (`/w/<workspace>/chat?c=…`) names the open one. A conversation holds up to 200 messages.
You can save up to 500 conversations across all workspaces. Delete a conversation to make room at the limit. An answer that fails isn't saved. One
that finishes after the page was closed is.

Nobody else can open them, not even a Team's Owners. People who leave a Team lose access to theirs in it until they
come back. They can still read and delete conversations in a workspace whose plan no longer has Chat. Deleting one
doesn't undo what was confirmed in it. Conversations are part of the [account export](api.md#exports), and stay until they, the
account or the Team are deleted.

## Set up a provider

Choose a model that can call functions. The [settings of AI](shared-settings.md#ai) are the same in every app.

| `Ai:Provider` | Needs | Notes |
|---|---|---|
| `vertex` | `Ai:ProjectId` | Gemini on Vertex AI, in `Ai:Location` (`global`). Uses the API's own Google credentials ([how Google finds them](https://cloud.google.com/docs/authentication/application-default-credentials)), on GKE through Workload Identity. Takes no key |
| `gemini` | `Ai:ApiKey` | The Gemini API |
| `anthropic` | `Ai:ApiKey`, `Ai:Model` | Claude |
| `openai` | `Ai:BaseUrl`, `Ai:Model`, usually `Ai:ApiKey` | OpenAI, or any server with the Chat Completions API. The base URL ends before `/chat/completions` |

The key belongs to the API alone: in the untracked `.env` for Compose, and as `ai-api-key` in the chart's Secret. With
network policies on, let the API reach the provider (`networkPolicy.extraEgress`), and for Vertex AI on GKE also the
metadata server. A gateway in front of the app has to wait at least 120 seconds for an answer, and pass on what comes before it
without holding it back: Chat lists each thing it looked up as it goes.

With Compose, [Ollama](https://docs.ollama.com/api/openai-compatibility) on your computer is at
`http://host.docker.internal:11434/v1`, if it listens on an address that containers reach. Don't open a model server without a
password to other networks.

## Choosing a model

The **Model** menu offers up to ten choices, including the default `Ai:Model`. The person's account keeps
the choice for every browser, and **Settings → General** has it too. Each saved answer names its model. An entry has an `Id`, an optional `Name`, and optional weights that say
how much usage one token counts as:

| Weight | For | Default |
|---|---|---|
| `UsageMultiplier` | An input token. The menu shows it, for example "(2x usage)" | 1 |
| `OutputMultiplier` | An output token, thinking included | `UsageMultiplier` |
| `CachedInputMultiplier` | An input token that the provider had cached | `UsageMultiplier` |

To charge each model what it costs, let one unit of `ai_tokens` be the price of one input token of your default model, and
divide the other prices by it. An entry with the ID of `Ai:Model` names and weighs the default.

```yaml
config:
  ai:
    provider: vertex
    projectId: example-project
    location: global
    model: gemini-helium
    models:
      - { id: gemini-helium, name: Helium, outputMultiplier: 4, cachedInputMultiplier: 0.25 }
      - { id: gemini-4-neon, usageMultiplier: 2, outputMultiplier: 8, cachedInputMultiplier: 0.5 }
```

## Thinking

Models that think before they answer take longer, and what they think counts as output. A turn of Chat ends after 90 seconds,
and a call to a model after 16,384 tokens of output, so ask Gemini 3 and later to think little: `Ai:ThinkingLevel=low`. The
values are `minimal`, `low`, `medium` and `high`, and some models refuse `minimal`. An entry in `Ai:Models` has its own
`ThinkingLevel`, which for the default model wins over `Ai:ThinkingLevel`. Leave it empty for a model that refuses the setting,
such as Gemini 2.5. Gemini gets it as `thinkingLevel`, Claude as `effort`, where `minimal` is `low`, and other servers as
`reasoning_effort`.

## Workspace usage

Chat uses the workspace's allowance in Accounts, as the meter `ai_tokens`. One message can take several calls to the
model, because it looks things up. Before each call the API checks the person's access and reserves an estimate. Once the answer
has ended, the API reports what all its calls used:

> (input - cached input) × `UsageMultiplier` + cached input × `CachedInputMultiplier` + output × `OutputMultiplier`,
> rounded up

History and what the tools returned count as input. If the allowance doesn't cover the next call, or Accounts can't be
reached, the answer stops there. Confirming an action uses nothing.

A message that gets no answer, because the model or Accounts failed or it looked up too much, isn't charged. That goes for 20
of them a day (UTC) in a workspace, and later ones count. An answer that was cut off after it began counts, and so does one that the
person stopped or whose page they closed.

If Accounts is away when an answer ends, the API stores what it used and sends it every minute until Accounts confirms it. The
log has a warning for each try, and an error if Accounts refuses the charge, which then isn't made. When the provider
doesn't say what a call used, nothing is charged and the answer stops there.

## Limits and troubleshooting

A message has up to 8,000 characters. It takes at most four calls to the model, eight tool calls and four proposed actions,
within 90 seconds. The API adds what was said before from the saved conversation, with what became of each proposal: up to 20
messages and 40,000 characters. A person can send ten messages or confirmations a minute.
These limits don't cap what the provider charges you.

- **Chat is off**: check `Ai:Provider` on the API.
- **This workspace can't use Chat**: its plan lacks `ai`, or the person is a Viewer.
- **The allowance is used up** (402 `usage-limit`): see **View usage**.
- **The provider refuses or fails**: check that the model can call functions, the credentials, the location, the quota and
  the network. The API's log has the reason. A changed Secret needs a restart of the API's pods.

[The API page](api.md#workspace-chat) lists the routes.
