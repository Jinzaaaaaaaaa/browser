# Native adblock bridge

This Windows x64 DLL wraps the official `adblock` 0.13.6 crate from Brave's
[adblock-rust](https://github.com/brave/adblock-rust). It compiles network and
cosmetic rules from Standard-format filter lists and hosts files. List format
is detected from the first rule after blank lines, comments, and list headers.
The host provides resources as upstream `Resource` JSON objects, allowing the
engine to resolve scriptlet injections and redirect resources locally.

Build from this directory with `cargo build --release --locked`. The installed
`x86_64-pc-windows-gnu` target and MinGW GCC linker must be available. Output:
`target/x86_64-pc-windows-gnu/release/search_browser_adblock.dll`.

All functions use the C calling convention. Handles are opaque tokens, never
addresses to dereference. Callers must pass valid readable input buffers and
must not unload the DLL while calls are running.

```c
void *sb_adblock_create(void);
int sb_adblock_add_filter_list(void *handle, const unsigned char *utf8, size_t length);
int sb_adblock_add_filter_list_with_permissions(void *handle, const unsigned char *utf8,
                                               size_t length, unsigned char permissions);
int sb_adblock_set_resources(void *handle, const unsigned char *json_utf8, size_t length);
int sb_adblock_finish(void *handle);
int sb_adblock_check(void *handle, const char *request_url, const char *source_url,
                     const char *request_type, const char *method);
char *sb_adblock_check_json(void *handle, const char *request_url, const char *source_url,
                            const char *request_type, const char *method);
char *sb_adblock_cosmetics_json(void *handle, const char *url,
                                const char *classes_json, const char *ids_json);
void sb_adblock_free_string(char *json_utf8);
void sb_adblock_destroy(void *handle);
```

`create` returns null on failure. `add_filter_list` and `finish` return 0 on
success. Add all lists before calling `finish`, which compiles the engine once.
Lists are UTF-8 byte buffers with explicit byte lengths (at most 64 MiB per list).
Check arguments are UTF-8, NUL-terminated strings. `check` returns 1 to block,
2 for an exception match, or 0 for no block. Important blocking rules take
precedence over exceptions. Errors return -1 for an invalid input/handle,
-2 for an invalid engine state, and -3 for an internal failure. Panics are
contained at the ABI boundary. Invalid requests must not be treated as blocks.
Destroying null, unknown, or already destroyed handles is a no-op.

`add_filter_list_with_permissions` propagates the permission byte into upstream
`ParseOptions.permissions`. The original `add_filter_list` grants zero extra
permissions. Hosts-format detection applies to both calls. The host must grant
trusted scriptlet permissions only to trusted list sources.

`set_resources` accepts at most 64 MiB of UTF-8 JSON containing an array of
upstream `Resource` objects, including base64 `content`, `kind`, and any
`permission`, `aliases`, and `dependencies`. It validates entries using upstream
resource storage, replaces the pending resource set, and returns the same
integer status codes as list loading. Call it before `finish`. The engine receives
the resources through `Engine::use_resources` after rule compilation.

`check_json` returns a JSON object with `should_block`, `exception`, and
`important` booleans; `redirect`, `rewritten_url`, and `csp` are strings or null.
`redirect` is the upstream replacement data URL. Apply redirect resources only
when `should_block` is true; apply `rewritten_url` only when it is false. CSP
directives are evaluated by the upstream document/subdocument request logic.

`cosmetics_json` returns `hide_selectors`, `procedural_actions`, `exceptions`,
and `generic_selectors` arrays; `injected_script` string; and `generichide`
boolean. Each `procedural_actions` entry is an upstream JSON-encoded action
string. `classes_json` and `ids_json` are required JSON arrays of raw class/ID
strings (without `.` or `#` prefixes); pass `[]` when absent. Each array is limited
to 1 MiB of JSON, 20,000 entries, and 4,096 UTF-8 bytes per entry. Generic selectors
respect the URL's exceptions and are empty when `generichide` is true.

Both JSON-returning calls return a readable owned UTF-8, NUL-terminated string
or null for an invalid input, wrong state, or internal failure. Copy/parse it
before calling `free_string` exactly once. Do not use a platform allocator to
release these strings. Strings remain owned independently of the engine handle.
Null and unknown pointers passed to `free_string` are ignored without
dereferencing them.

The bridge disables the upstream `single-thread` feature and serializes native
engine access. Destroy/reload and checks cannot invalidate each other's handles.
The native code never performs network requests.

The `adblock` dependency is MPL-2.0; preserve its license and any applicable
dependency notices when distributing the compiled DLL. See `Cargo.lock` for
the pinned dependency graph.
