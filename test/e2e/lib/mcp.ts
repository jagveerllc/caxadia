// An MCP client on the official TypeScript SDK over Streamable HTTP, authenticated with a bearer (an agent's cax_
// credential or a human's access token), against the app's /mcp (through nginx, as a real client reaches it).
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StreamableHTTPClientTransport } from '@modelcontextprotocol/sdk/client/streamableHttp.js';
import type { Json } from './api.ts';
import { APP } from './env.ts';

export type ToolResult = { isError: boolean; text: string; json: Json };

export class Mcp {
  private constructor(readonly client: Client) {}

  static async connect(bearer: string): Promise<Mcp> {
    const transport = new StreamableHTTPClientTransport(new URL(`${APP}/mcp`), {
      requestInit: { headers: { Authorization: `Bearer ${bearer}` } },
    });
    const client = new Client({ name: 'caxadia-e2e', version: '1.0.0' });
    await client.connect(transport);
    return new Mcp(client);
  }

  /** Calls a tool. A refused call (the server's McpException) comes back as `isError` with its message. */
  async call(name: string, args: Record<string, unknown> = {}): Promise<ToolResult> {
    const result = await this.client.callTool({ name, arguments: args });
    const text = ((result.content as { type: string; text?: string }[] | undefined) ?? [])
      .map((c) => (c.type === 'text' ? (c.text ?? '') : ''))
      .join('');
    let json: unknown = null;
    try {
      json = JSON.parse(text);
    } catch {
      // A plain-text message (an error).
    }
    return { isError: !!result.isError, text, json };
  }

  /** A tool that must succeed: its JSON. */
  async ok(name: string, args: Record<string, unknown> = {}): Promise<Json> {
    const result = await this.call(name, args);
    if (result.isError) throw new Error(`MCP ${name} failed: ${result.text}`);
    return result.json;
  }

  close(): Promise<void> {
    return this.client.close();
  }
}
