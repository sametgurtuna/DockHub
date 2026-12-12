// Types for DockHub launcher plugins (docs/plugin-sdk.md). Reference them from a plugin's script with
//   /// <reference path="dockhub-plugin.d.ts" />
// and add // @ts-check to have your editor check the calls.

declare namespace DockHubPlugin {
  /** What the plugin's handler gets when the user opens a command or types in it. */
  interface CommandContext {
    /** What is typed after the command's chip (or after the alias and a space). */
    query: string;
  }

  /** copy and paste put text on the clipboard (paste also presses Ctrl+V in the window behind the launcher). */
  interface CopyAction { type: 'copy' | 'paste'; title?: string; text: string; }
  /** Opens an http or https link in the browser. */
  interface OpenAction { type: 'open'; title?: string; url: string; }
  /** Calls the plugin's dockhub.action(id) handler with value; it answers like a command (a view, or nothing to close). */
  interface RunAction { type: 'run'; title?: string; id: string; value?: unknown; }
  type Action = CopyAction | OpenAction | RunAction;

  interface Item {
    title: string;
    subtitle?: string;
    /** A Segoe Fluent Icons code such as "E8A7", or one emoji. */
    icon?: string;
    /** Short text at the row's right edge, such as a count. */
    accessory?: string;
    /** Enter runs the first, Ctrl+Enter the second (at most 6). */
    actions?: Action[];
  }

  interface ListView {
    type?: 'list';
    items: Item[];
    /** Shown instead of the list when it is empty. */
    emptyText?: string;
    /** Replaces the hint in the empty text box. */
    placeholder?: string;
  }

  interface Field {
    id: string;
    type?: 'text' | 'textarea' | 'choice' | 'toggle';
    label?: string;
    value?: string | boolean;
    /** For choice fields. */
    options?: string[];
    placeholder?: string;
  }

  interface FormView {
    type: 'form';
    title?: string;
    fields: Field[];
    /** The dockhub.action id called with (undefined, { fieldId: value, ... }) when the form is sent. */
    submit: string;
    submitTitle?: string;
  }

  /** Closes the launcher. Returning nothing does the same. */
  interface Close { close: true; }

  type View = ListView | FormView | Close | null | undefined | void;

  interface HttpRequest {
    /** An https address on a host listed in permissions.network. */
    url: string;
    method?: 'GET' | 'POST' | 'PUT' | 'DELETE';
    headers?: Record<string, string>;
    /** Up to 64 KB. */
    body?: string;
  }

  interface HttpResponse {
    status: number;
    ok: boolean;
    contentType?: string;
    /** The answer's headers with lower-case names, such as x-ratelimit-remaining (DockHub 1.3.2 and newer; never cookies). */
    headers?: Record<string, string>;
    /** The answer as text, up to 1 MB. */
    body: string;
  }

  interface Api {
    /** 1 for DockHub 1.3. */
    readonly apiVersion: number;
    /** DockHub's language: en, tr, de or es. */
    readonly language: string;
    /** Handles a command from the manifest. A view command is asked again as the user types. */
    command(id: string, handler: (context: CommandContext) => View | Promise<View>): void;
    /** Handles "run" actions and form submits. */
    action(id: string, handler: (value: any, form: Record<string, string | boolean | null>) => View | Promise<View>): void;
    settings: {
      /** The manifest's settings with the user's values (secrets decrypted). */
      get(): Promise<Record<string, any>>;
      onChange(handler: (settings: Record<string, any>) => void): void;
    };
    /** Saved on this PC for the plugin, up to 256 KB in all. */
    storage: {
      get(key: string): Promise<any>;
      set(key: string, value: unknown): Promise<void>;
    };
    http: { request(request: HttpRequest): Promise<HttpResponse>; };
    /** Needs permissions.clipboard. */
    clipboard: { copy(text: string): Promise<void>; };
    /** Needs permissions.notifications. */
    notify(notification: { title: string; body?: string }): Promise<void>;
    /** http or https links, at most one every two seconds. */
    openUrl(url: string): Promise<void>;
    /** Needs permissions.screen. The color the user clicks as "#RRGGBB", or null when they cancel. */
    screen: { pickColor(): Promise<string | null>; };
  }
}

declare const dockhub: DockHubPlugin.Api;

interface Window {
  dockhub: DockHubPlugin.Api;
}
