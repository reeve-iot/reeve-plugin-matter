# Matter vendor packs

A vendor pack is a data file that teaches this plugin a manufacturer's own Matter clusters and maps them onto Reeve's canonical fields.

Nothing vendor-specific ships in the plugin, and the plugin works without any pack. A pack is data only, with no code and no scripts. An operator adds a pack by putting its manifest URL in the instance's Vendor pack sources setting (`VendorPackSources`), one URL per line; a line starting with `#` is a comment. Because source URLs can contain credentials, the setting is declared sensitive, so the host masks its stored value in the config form. An edit replaces the whole list, so keep a copy. The Endpoints view lists each source by its safe URL.

If you arrived from the Endpoints view's "No vendor pack maps `0x...`" line, read [Rules that bite](#rules-that-bite) and then [Starting a pack](#starting-a-pack).

## Rules that bite

Five things pack authors get wrong.

1. Bump `version` in `pack.json` whenever any file in the pack changes. Only `pack.json` is fetched conditionally: the plugin stores the manifest's `ETag` and sends it back as `If-None-Match`, and a `304` ends the fetch for that source without re-reading the ZAP files. A ZAP file edited alone stays invisible while that ETag stands. Bumping `version` changes the manifest's bytes, which changes the ETag on a server that derives it from content. The plugin never sends `If-Modified-Since`, so `Last-Modified` revalidates nothing.

2. A source URL that carries a credential gets no failure details, and a secret in the URL path is published in full. If the configured URL has userinfo (`https://user:pw@...`) or any query string, including an innocent `?v=2`, every failure for that source shows one fixed line instead of the server's words: "the reason is withheld: a credential in the source URL is not supported, and a failure may quote it". The query is sent with the `pack.json` request only, so ZAP files served behind `?token=` fail. Userinfo is stripped before the request. You still see which source failed, and nothing more. In the other direction, the safe form of a URL keeps scheme, host, port and path, so a secret in the path appears in the log, in storage and in the Endpoints view. Never put a secret in the path. Serve packs from a URL anyone on your network may read, or put access control in front of the whole host. Text that the pack document itself contains is never withheld in compile issues, so a hostile pack server can publish its own token there.

3. A pack's state field is blank until the device reports it at least once. Nothing re-reads a manufacturer cluster after commissioning. The values read at commissioning live on the node record and are used only for profile selection and the checks below. The value a canonical field shows comes from the node's subscription and nowhere else. The Endpoints view says `not reported yet` for this, and it is not a fault: the field is waiting for the device's next report (the subscription's requested max interval is 300 s).

4. `name` is an identifier, while `version` and every profile `name` are display strings. `name` must match `^[a-z0-9][a-z0-9-]{0,63}$`, and a manifest carrying anything else is rejected whole, with one `Manifest` issue. `version` and profile `name` are checked only for length (1 to 64 code points, any characters), and `labels` values may be empty. Wherever the plugin renders one, it bounds and escapes it: control, format, line-separator and paragraph-separator code points become `\uXXXX` (newline, carriage return and tab become `\n`, `\r` and `\t`), `<`, `>` and `&` become entities, and the Markdown markers ``[ ] * _ ` ~ #`` take a backslash. A backslash is doubled. Where the text appears in a code span, the entities and the Markdown markers are left as they are. Never key anything off display strings.

5. One pack per vendor id, and 128 clusters bind both your pack and the merged schema. The first source in config order that compiles for a vendor id wins, and a second pack claiming the same `vendorId` is refused whole with an issue naming the winner.

   One pack spends a single budget of 128 clusters and 4096 carried structs across every file it names, file by file. Once that budget is gone the files after it are not read, and each says so in a `ZapFile` issue. A single file may hold at most 64 clusters, and those after the 64th in the file are dropped. The merged schema, every pack together, is bounded again by 128 clusters and 3,915,776 bytes (3.7 MiB), counted as the load frame carries it (each quote in the schema JSON takes six bytes there). Clusters past either cap are dropped with their bindings, each under its own locator (`clusters` or `schema size`), and which ones survive follows ascending cluster id.

## What a pack is

| Part | What it is |
|---|---|
| `pack.json` | the manifest: which ZAP files, which vendor, which canonical fields the clusters map onto |
| ZAP XML files | the manufacturer clusters in CHIP ZAP syntax: attributes, commands, structs |

One URL names the manifest, and the ZAP files are named by relative path inside it and fetched from the same directory. The plugin parses and compiles a pack and pushes the cluster definitions to the adapter, so matter.js can encode vendor commands. Reads and subscription reports are unaffected: matter.js decodes them against its global model, so vendor attribute values arrive as generic TLV keyed by id whether a pack is loaded or not.

Every replica compiles the pack for itself from the stored bundle. One replica fetches (it holds the `vendor-pack-fetch` lease), and the schema is loaded into the adapter by the replica that owns the session, or by whichever replica is asking when the host cannot say who owns it.

## Serving a pack

Any static web server will do. Put the files in one directory, for example:

```
https://packs.example.com/acme/pack.json
https://packs.example.com/acme/acme-info.xml
https://packs.example.com/acme/acme-effects.xml
```

Add `https://packs.example.com/acme/pack.json` as a line in Vendor pack sources. The server should send an `ETag` for `pack.json` (nginx, Caddy, S3 and GitHub Pages all do), and you must bump `version` when anything changes.

- Any `http://` or `https://` URL works. `https://` is validated by the host's HTTP client with no relaxation, and `http://` is the operator's choice and is not blocked. A URL that is not an absolute http(s) URL is a `Source` fault: no request is made and no retry is ever scheduled, so only an edit to the source list clears it.
- The plugin's `http.outbound` permission is optional and must be granted for any fetch. Without it each source records "the http.outbound permission is not granted, so no pack can be fetched". The plugin's manifest allows any host including private addresses, subject to the host's own egress policy, which can refuse a host with "the plugin may not reach host".
- Redirects are followed by the host's client. A redirect that lands on another origin is logged as a warning. A redirect from `https` down to plain `http` fails the fetch, and the last good pack stays in use, because plain `http` can be altered in transit. ZAP paths still resolve against the configured URL, not the one a redirect landed on.
- A `zap` path must stay inside the manifest's own directory on the same origin: no leading `/`, no `..`, no `:`, no `%`, no backslash, no query or fragment, no trailing `/`, only `[A-Za-z0-9._/-]` and 1 to 200 characters. Subdirectories are fine. Files are fetched without conditional requests, must be valid UTF-8 (a BOM is stripped) and are never fetched twice.

| Timing | |
|---|---|
| tick | every 5 min |
| refetch of a source with no error | every 24 h |
| retry after a failure | 15 min |
| retry after a `Source` fault | never |
| per-request timeout | 30 s |
| whole-pack timeout | 2 min |
| one pass's budget | 4 min, then the next tick carries on |

A failed fetch changes nothing in force: the last good pack keeps working and the failure is shown against its source. The Refresh vendor packs instance action forces a pass, except for `Source` faults. On a replica that does not hold the fetch lease it ends in an error and fetches nothing, so run it again until it reaches the lease holder. Nothing is fetched until the adapter session has been established once; the Refresh action runs a pass regardless.

| Limit | Value |
|---|---|
| sources per instance | 32 lines (blank lines and `#` comments skipped, duplicates collapsed) |
| one source line | 2048 characters |
| one file (manifest or ZAP) | 1 MiB |
| whole pack | 4 MiB (the ZAP budget shrinks as it is spent) |
| ZAP files per pack | 1 to 16, no duplicates |
| clusters one pack compiles | 128, spent across its ZAP files |
| clusters in the adapter schema | 128 across all packs |
| bytes in the adapter schema | 3,915,776 as framed (3.7 MiB), across all packs |

With more than 32 lines, the first 31 are fetched and one row names the rest (the first three by URL).

## The ZAP files

Standard CHIP ZAP XML: a root element holding `<struct>` and `<cluster>` children. DTDs are prohibited and no external entity is resolved.

### Cluster ids

A cluster id is either a short `<code>` plus the cluster's `manufacturerCode`, which combine into the full MEI (`0xFFF1` + `0xFC10` gives `0xFFF1FC10`), or a full MEI written out as `<code>`, in which case a `manufacturerCode`, if present, must agree with its top 16 bits.

- The result must be a manufacturer cluster: a non-zero vendor prefix and a suffix in `0xFC00` to `0xFFFE`. A pack may add clusters and never replace a standard one.
- The vendor prefix must be `0xFFF4` or below. matter.js builds a model above it and then throws on every id a read, subscribe or invoke needs, so the parser and the adapter both refuse it.
- Every cluster in a pack must belong to the pack's own `vendorId`. One that does not is dropped with a `Cluster` issue.

Attribute and command codes may likewise be short or full MEIs, and a full one must carry the cluster's own vendor prefix.

| Element | Id suffix range |
|---|---|
| attribute | `0x0000` to `0x4FFF` (`0xF000` to `0xFFFE` is a global attribute) |
| command | `0x00` to `0xFF` |
| struct field (`fieldId`) | `0x00` to `0xDF`, because above that matter.js makes the id global and throws on `0xFF` |

A struct field with no `fieldId` takes its position in element order.

### Types

`type` is a ZAP type name, which the plugin maps to the matter.js type the adapter accepts. The right-hand column is exactly what the adapter holds.

| ZAP type | matter.js type | | ZAP type | matter.js type |
|---|---|---|---|---|
| `boolean` | `bool` | | `char_string`, `long_char_string` | `string` |
| `int8u` | `uint8` | | `octet_string`, `long_octet_string` | `octstr` |
| `int16u` | `uint16` | | `enum8` | `enum8` |
| `int24u` | `uint24` | | `enum16` | `enum16` |
| `int32u` | `uint32` | | `bitmap8` | `map8` |
| `int64u` | `uint64` | | `bitmap16` | `map16` |
| `int8s` | `int8` | | `bitmap32` | `map32` |
| `int16s` | `int16` | | `percent` | `uint8` |
| `int32s` | `int32` | | `percent100ths` | `uint16` |
| `int64s` | `int64` | | `epoch_s`, `utc` | `uint32` |
| `single` | `single` | | `epoch_us` | `uint64` |
| `double` | `double` | | `fabric_idx`, `status` | `uint8` |
| | | | `vendor_id`, `endpoint_no` | `uint16` |
| | | | `node_id` | `uint64` |

Anything else is an unknown type and drops that attribute, or the whole command or struct that holds the field. That includes `int40u`, `int48u` and `bitmap64`: no ZAP name maps onto them, so a pack cannot use them.

Lists are written either as `type="array" entryType="int32u"` or as `type="int32u" array="true"`. A struct is referenced by its `name`, and structs travel with the clusters whose attributes or command fields reach them. A struct may not reuse a type name matter.js resolves first, which means every name in the table above and every matter.js global type. A struct reference cycle drops every struct on the cycle and everything that reaches one.

Names of clusters, attributes, commands and struct fields must match `^[A-Za-z][A-Za-z0-9_]{0,127}$`. matter.js camelizes names, which folds case and drops underscores, so `Set_Speed` and `setSpeed` collide and the second is dropped as "defined twice".

A `<command>` is a request unless `source="server"`, and a `response="Name"` must name a response command defined in the same cluster, or the request is dropped. `response="status"` means "answered by a status alone" and needs nothing defined. An `<attribute side="client">` is skipped.

### Parser limits

| Limit | Value |
|---|---|
| file length | 1 MiB of characters |
| element nesting | 32 levels |
| clusters per file | 64 |
| clusters a whole pack compiles | 128, one budget spent file by file |
| structs declared per file | 1024 |
| structs one cluster carries | 256 |
| structs all clusters in a file carry | 4096 |
| structs a whole pack carries | 4096, one budget spent file by file |
| issues listed per file or per pack | 100, then a count |

A file that hits a per-file cap drops the clusters from that point on and the rest of the pack carries on. A file reached after the pack-wide budget is spent is not read at all, and its `ZapFile` issue says the pack has spent its 128 clusters or its 4096 carried structs.

## The manifest

The full JSON Schema is [`src/Reeve.Plugins.Matter/VendorPacks/vendor-pack.schema.json`](../../src/Reeve.Plugins.Matter/VendorPacks/vendor-pack.schema.json). The plugin validates with its own reader, which also enforces two rules the schema cannot: a duplicate key anywhere rejects the manifest, and so does a lone surrogate in any string.

### Top level

| Key | Required | Rule |
|---|---|---|
| `packFormat` | yes | exactly `1` |
| `name` | yes | `^[a-z0-9][a-z0-9-]{0,63}$`, identifies the pack in issues and in the view |
| `version` | yes | 1 to 64 code points, any characters. Bump it on every change to any file |
| `vendorId` | yes | 1 to `0xFFF4` (65524), as a decimal integer |
| `zap` | yes | 1 to 16 unique relative paths |
| `profiles` | no | selector plus entries. Without it only bindings that need no table can apply |
| `bindings` | yes | may be empty, so a pack that only teaches the adapter its clusters is legal |

Any other key rejects the manifest whole and names the key. Every number in the manifest is bounded to plus or minus (2^53 - 1), so a JavaScript validator sees the same value the plugin does.

### `bindings[]`

```json
{ "canonical": "light.effect", "cluster": "AcmeEffects", "table": "effects",
  "command": { "name": "StartEffect", "fields": { "Effect": "$value" } },
  "state": { "attribute": "ActiveEffect" } }
```

| Key | Required | Rule |
|---|---|---|
| `canonical` | yes | `^[a-z]+\.[A-Za-z]+$`, at most 64 code points, and known to the running Reeve (see below) |
| `cluster` | yes | a `<name>` of a cluster in this pack's ZAP files |
| `command` | yes | `{ "name": ..., "fields": { ... } }`, naming a request command of that cluster |
| `table` | one of | names a table carried by at least one profile entry, for a list-valued field |
| `scale` | one of | `{ "canonical": [min,max], "device": [min,max] }`, for a numeric field |
| `state` | no | `{ "attribute": ... }`, an integer attribute of the same cluster |
| `clear` | no | `{ "command": ..., "fields"?: ..., "state"?: ... }`, what choosing `none` sends. List-valued fields only |

`table` and `scale` are mutually exclusive, and a manifest with both is rejected whole. A list-valued canonical field needs a `table` and a numeric one needs a `scale`, otherwise the binding is a `Binding` issue. A second binding for the same `canonical` in one pack is a `Binding` issue. Without `state`, a field is write-only: the device takes the command and the canonical field never shows a value.

### The command template

`fields` is keyed by the ZAP `<arg name="...">`, and each value is either the string `"$value"` or a constant.

- `$value` must appear exactly once, and the field it fills must be an integer type: `uint8` to `uint64`, `int8` to `int64`, `enum8` or `enum16`.
- A field the template omits is not sent. That is legal only for an `optional="true"` arg, and a mandatory arg left out fails the binding.
- Constants must fit the arg's type:

| Type | A constant may be |
|---|---|
| integer or enum | an in-range whole number (`2.0` and `1e2` count, `1.5` does not) |
| `map8`, `map16`, `map32` | `0` only, because a pack's schema names no bits and matter.js refuses a bit it cannot name |
| `bool` | `true` or `false` |
| `string` | a string |
| `octstr` | a string of hex digit pairs, no prefix |
| `single`, `double` | a number |
| a list or a struct | nothing, since it cannot take a constant |

### Tables

```json
"tables": { "effects": { "rainbow": 4, "fire": 19, "twinkle": [30, 31] } }
```

A table maps a canonical token to device values. Tokens are `snake_case` (`^[a-z0-9]+(_[a-z0-9]+)*$`, at most 64 code points) and the frontend humanises them. Manifest order is the order the allowed values are offered in. One table lists at most 128 tokens, and one token reads back from at most 16 device values. Past either limit the manifest is rejected whole, not trimmed, because every token reaches the device descriptor. The schema states the same bounds as `maxProperties` and `maxItems`.

- A token sends its first value and reads back any of them.
- A row whose value does not fit the integer type that the `$value` field sends is dropped with a `Profile` issue.
- A value already claimed by an earlier row drops the later row, because the two could not be told apart on the way back.
- A table that ends up empty makes the binding refuse on every device that would select it.

### Clearing a field

A list-valued field is cleared by choosing the token `none`, and a pack says what that sends:

```json
{ "canonical": "light.effect", "cluster": "AcmeEffects", "table": "effects",
  "command": { "name": "StartEffect", "fields": { "Effect": "$value" } },
  "state": { "attribute": "ActiveEffect" },
  "clear": { "command": "StopEffect" } }
```

- With a `clear`, `none` is advertised first in the field's option list and commanding it sends `clear.command`. Without one, the field offers no clear and commanding `none` is refused.
- `none` is a reserved token. A table row may not be named it, and a manifest that does is rejected whole.
- `clear.fields` takes constants under the same rules as a command template's constants, and never `$value`. Every mandatory field of `clear.command` must be present.
- `clear.state` names the device value, or up to sixteen of them, that read back as `none`. Omit it and a value no table names reads `null` and counts one `RuntimeState` issue. The table gets first refusal, so a value it names is that effect even if a clear also lists it. Naming values without a `state` on the binding to read them from is a `Binding` issue.
- A clear applies only where the device's `AcceptedCommandList` carries `clear.command`. Where it does not, the field is still published, without `none`, with one `Binding` issue.
- An empty value (`""`) is accepted as an alias for `none` wherever a clear applies, because that is what a text-shaped control sends for "no value".
- Only a field chosen from a list may declare a clear.

A device may not report the cleared state at all. The attribute a pack reads for a list-valued field is often a "last selected" marker rather than a "currently running" one. Measure it on the hardware before writing `clear.state`, and do not assume a reset lands on 0.

### Scales

```json
"scale": { "canonical": [0, 100], "device": [1, 255] }
```

The mapping is linear, rounded away from zero and clamped at both ends, and a reversed `device` range is an inverted mapping. The descriptor advertises the canonical range with step 1. A scale is refused at compile time when the canonical range is empty or reversed, when the two device bounds are equal, when a bound is not finite or a device bound is past plus or minus (2^53 - 1), when the canonical range reaches outside the slot's own range (0 to 100 for a `percent` slot), or when either end of the scale, after rounding, does not fit the `$value` field's integer type.

### On/off fields

A canonical field that is simply on or off carries neither a table nor a scale. Its `$value` fills a `boolean` command field, and its state attribute, if it has one, must be `boolean` too:

```json
{ "canonical": "light.musicMode", "cluster": "AcmeEffects",
  "command": { "name": "SetMusic", "fields": { "On": "$value" } },
  "state": { "attribute": "MusicOn" } }
```

Two bindings may drive the same command with different canonical fields, because the one-binding-per-field rule counts canonical fields, not commands. A field that must be on for another to mean anything says so with a constant:

```json
{ "canonical": "light.musicEffect", "cluster": "AcmeEffects", "table": "musicEffects",
  "command": { "name": "SetMusic", "fields": { "On": true, "EffectId": "$value" } },
  "state": { "attribute": "MusicEffect" } }
```

Setting both in one canonical command sends the command twice, once per field, in the order the command lists them. A boolean state attribute reads back from `true` or `false` and from `0` or `1`. Anything else reads `null` and counts one runtime issue.

### Profiles

```json
"profiles": {
  "selector": { "cluster": "AcmeInfo", "attribute": "ModelCode" },
  "entries": {
    "7": { "name": "Acme Strip", "sku": ["AC-7"],
           "tables": { "effects": { "rainbow": 4, "fire": 19, "twinkle": [30, 31] } },
           "labels": { "rainbow": "Rainbow" } }
  }
}
```

The selector must name an integer attribute of one of this pack's own clusters. If it does not, the whole `profiles` block is dropped with a `Profile` issue and each table binding becomes a `Binding` issue on the source row. Entry keys are decimal digits in canonical form (no leading zeros), 1 to 20 of them, and must be reachable by the selector attribute's type, so `"07"` and a value past the type's maximum are refused.

At runtime the device's own selector value picks the entry:

- The value comes from the manufacturer-cluster read taken at commissioning and must be present there as a JSON number. A device that reports its model code as the string `"7"` selects nothing.
- If the device's whole value blob for that cluster exceeded 4096 bytes it was dropped, and the selector with it.
- No value read, a value no entry names, or two endpoints reporting different values means no profile, a located `Profile` issue, and every table binding refused for that node.

`sku` and `labels` are read and validated but not used. Keep them for documentation.

## Which canonical fields a pack can bind

The list is fixed by the plugin and resolved by reflection against the Reeve contracts the host is running:

| Canonical | Kind | Needs | Shown as |
|---|---|---|---|
| `light.effect` | list of tokens | a `table` | "Effect" on a light |
| `light.effectSpeed` | number, unit `percent` (0 to 100) | a `scale` | "Effect speed" on a light |
| `light.musicMode` | on or off | neither | "Music mode" on a light |
| `light.musicEffect` | list of tokens | a `table` | "Music effect" on a light |

A field the running Reeve does not carry is one `Binding` issue ("`<key>` is not a field this Reeve version accepts from a pack") and nothing else in the pack is affected. Write the binding anyway if the field is what your device offers, because it starts working when the host carries the field. A binding to any other key is the same `Binding` issue, since a pack cannot invent a canonical field.

## When a field appears on a device

Compiling a binding is not the same as attaching it. The plan for one node is computed per replica from the stored node record and the compiled packs. A field is attached when all of these hold:

1. The node's `vendorId` matches the pack's. A node of another vendor is simply not this pack's business, and no issue is raised.
2. The endpoint carries the cluster, both in its manufacturer clusters as recorded at commissioning and in its `ServerList`.
3. The cluster answered when the node was interviewed. A cluster read that timed out is stored by its id alone, and the plan refuses it with "the cluster did not answer when the node was interviewed" until the next re-interview.
4. The device accepts the command: the binding's command id must be in the cluster's accepted command list.
5. The device reports the state attribute, if the binding declares one. A `state.attribute` missing from the cluster's attribute list refuses the whole field, not just its read-back. If your device does not list the attribute, drop `state` from the binding and keep the command.
6. There is exactly one device to attach it to. A vendor cluster on an endpoint that is itself a canonical device attaches there. On an endpoint that publishes no device, which is the usual case, it attaches to the node's single device, and only if the node has exactly one device and no device-less endpoint whose Descriptor never answered, because such an endpoint could be a second lamp. Otherwise the binding refuses and names what is in the way. A folded button endpoint's clusters belong to the node's aggregate device at `{nodeId}:0`.
7. No two vendor endpoints claim the same field on the same device. If they do, none is attached and the issue names both, because choosing by array order would send the command to whichever lamp came first.
8. The descriptor has room for it. A field the standard cluster mapping already published is never overridden, and the pack's value is silently not applied. A slot that does not apply to the device's class at all (a light field on a switch) is reported under "Planned fields the descriptor refused".
9. The adapter holds the cluster. Commands are encoded by matter.js against the schema the plugin pushed, so a cluster the adapter never loaded cannot encode one. The `Adapter:` line in the Endpoints view shows this.

A pack change re-plans every node and republishes the descriptors whose pack fields changed, so a field appears or disappears without a restart.

### When a command is sent

- Values the pack owns are taken out of the command and sent as vendor invokes to the vendor cluster's own endpoint. Everything else goes down the standard path unchanged.
- A value the pack owns but cannot carry, such as a token no table row names or a number on a list field, refuses the whole command before any invoke is sent, and the refusal names what the device does offer.
- Canonical keys match exactly, case included: `Light.Effect` is not `light.effect` and is left to the standard path.

## Reading the Endpoints view

The plugin's Endpoints view is where a pack's whole life is visible. It is rendered from stored records only, with no live reads.

Vendor pack sources has one row per configured line: the safe URL, the pack name and version in force, the last successful fetch, and every problem found for that source.

Under each manufacturer cluster on an endpoint:

```
- Pack: **acme 2026.09.11** (`a1b2c3d4e5f6`), profile: Acme Strip
- Planned: `light.effect`
- `light.effect` on 42:1 — not reported yet
- Adapter: loaded
```

`Planned` is what the engine attached for that cluster. Each field line after it ends with the field's state: `reported by the device`, `not reported yet`, `not reported to this replica, which receives none of the adapter's frames` on a replica that does not own the adapter session, or `no state attribute, so it carries commands only`. A field with a clear command adds `, cleared with` and the command name. `Adapter:` is what the adapter answered for that cluster id: `loaded`, an error in the adapter's own words, "the adapter refused the whole schema" with its reason, "the adapter's answer does not name this cluster", or "no load has been answered on this replica".

Per node, the view shows Vendor pack issues (everything the plan refused) and Planned fields the descriptor refused. A node whose PartsList runs past the walk ceiling says how many endpoints were not read (see [Walking the PartsList](matter-cluster-mapping.md#walking-the-partslist)).

The Endpoints view shows an issue as `locator: message`, where a locator is something like `acme-effects.xml › AcmeEffects › SetSpeed` or `pack.json › bindings[1] (light.effectSpeed)`. The log line reads `[Level] pack: locator — message`.

| Level | Example | What drops |
|---|---|---|
| `Source` | the configured source is not an http(s) URL, is longer than 2048 characters, or is past the 32-source cap | nothing; no request is made and no retry is ever scheduled |
| `Fetch` | 404, timeout, bad certificate, an undecodable ZAP file, a stored bundle that is missing or unreadable, missing `http.outbound` | nothing; the last good pack stays; retried in 15 min |
| `Manifest` | invalid JSON, a manifest rule broken, unknown `packFormat`, a bad `zap` path, a `vendorId` already claimed by another pack | a new or changed pack is not taken at fetch time and the last good one stays (retried in 15 min); a second pack for a claimed vendor id is dropped whole |
| `ZapFile` | malformed XML, a file missing from the bundle, a parser limit hit, a file not read because the pack's 128-cluster / 4096-struct budget is spent | the clusters in that file and the bindings naming them |
| `Cluster` | wrong vendor, duplicate id or name, past the 128-cluster cap or the 3.7 MiB schema size cap | that cluster and its bindings |
| `Element` | unknown type, bad code, struct cycle, name collision | that attribute / command / struct and whatever depends on it |
| `Binding` | unknown cluster or command, `$value` misplaced, a canonical key the host does not have, a `clear.state` value outside the state attribute's range, or any refusal in [When a field appears on a device](#when-a-field-appears-on-a-device) | that one field |
| `Binding` | the device does not accept `clear.command` | the clear only; the field keeps its own options |
| `Profile` | selector not an integer attribute, unusable entry key, a table row out of range or clashing, no profile selected for a device | table bindings, for that device or that pack |
| `RuntimeState` | the device reported a value no table row names | that field reads null; the counter in the view increments |
| `RuntimeState` | an on/off state attribute reporting neither a boolean nor 0/1 | that field reads null; the counter in the view increments |
| `Registry` | a rebuild that could not run at all | nothing; the previous view stands |
| `Registry` | more than 200 issues from one source (`N more issues from this source are not listed`) | the issues past the 200th are not listed |

`RuntimeCommand` and `AdapterLoad` are reserved levels. An unknown stored level decodes as `Fetch`, so it reads as retryable. The Endpoints view renders at most 500 issue rows per page.

## Starting a pack

For a manufacturer cluster no pack maps, the Endpoints view prints "No vendor pack maps `0x...`" and lists the cluster's attribute and command ids above it. Split the 32-bit cluster id: the high 16 bits are `manufacturerCode` and the low 16 are `<code>`. Attribute and command codes are the low 16 bits of their ids. A ZAP file starts like this:

```xml
<cluster manufacturerCode="0xFFF1">
  <name>...</name><code>0xFC10</code>
  <attribute side="server" code="0x0000" type="...">...</attribute>
  <command source="client" code="0x00" name="..."/>
</cluster>
```

- `<name>` is your own identifier for the cluster (`^[A-Za-z][A-Za-z0-9_]{0,127}$`) and is what the manifest's `binding.cluster` refers to. It is not on the wire.
- The attribute's element text is its name, and `type` is a ZAP type from the table above. Take the type from the vendor's documentation, or from watching the values the view prints under `- Values:`.
- A `<command name="...">` needs its `<arg name="..." type="..."/>` children, which the view cannot show. Mark an arg the device tolerates being absent `optional="true"`.

Then write the manifest, starting from `{ "packFormat": 1, "name": "...", "version": "...", "vendorId": <decimal vendor id>, "zap": ["<file>.xml"], "bindings": [] }`. Pick a canonical field from the table above, name the cluster and the command, put `$value` in the arg that carries the value, and add a `table` (with a profile that carries it) or a `scale`.

## Worked example

A complete pack. The vendor id is `0xFFF1` (65521).

`acme-info.xml` — the cluster the profile selector reads:

```xml
<configurator>
  <cluster manufacturerCode="0xFFF1">
    <name>AcmeInfo</name><code>0xFC00</code>
    <attribute side="server" code="0x0000" type="int32u">ModelCode</attribute>
  </cluster>
</configurator>
```

`acme-effects.xml` — the cluster the bindings drive:

```xml
<configurator>
  <struct name="AcmeEffectConfig">
    <cluster code="0xFC10"/>
    <item fieldId="0" name="Mode" type="int8u"/>
    <item fieldId="1" name="Colors" type="array" entryType="int32u" optional="true"/>
  </struct>
  <cluster manufacturerCode="0xFFF1">
    <name>AcmeEffects</name><code>0xFC10</code>
    <attribute side="server" code="0x0000" type="int32u">ActiveEffect</attribute>
    <attribute side="server" code="0x0001" type="boolean">MusicOn</attribute>
    <attribute side="server" code="0x0002" type="int32u">MusicEffect</attribute>
    <command source="client" code="0x00" name="StartEffect" optional="false">
      <arg name="Effect" type="int32u"/>
      <arg name="Transition" type="int16u" optional="true"/>
    </command>
    <command source="client" code="0x01" name="SetSpeed" optional="false">
      <arg name="Speed" type="int8u"/>
    </command>
    <command source="client" code="0x02" name="SetSegments" optional="true">
      <arg name="Segments" type="AcmeEffectConfig" array="true"/>
    </command>
    <command source="client" code="0x03" name="StopEffect" optional="false">
    </command>
    <command source="client" code="0x04" name="SetMusic" optional="false">
      <arg name="On" type="boolean"/>
      <arg name="EffectId" type="int32u" optional="true"/>
    </command>
  </cluster>
</configurator>
```

`pack.json`:

```json
{
  "packFormat": 1,
  "name": "acme",
  "version": "2026.09.11",
  "vendorId": 65521,
  "zap": ["acme-info.xml", "acme-effects.xml"],
  "profiles": {
    "selector": { "cluster": "AcmeInfo", "attribute": "ModelCode" },
    "entries": {
      "7": {
        "name": "Acme Strip",
        "sku": ["AC-7"],
        "tables": { "effects": { "rainbow": 4, "fire": 19, "twinkle": [30, 31] } },
        "labels": { "rainbow": "Rainbow", "fire": "Fire", "twinkle": "Twinkle" }
      },
      "8": { "name": "Acme Bulb", "tables": { "effects": { "fire": 2 } } }
    }
  },
  "bindings": [
    { "canonical": "light.effect", "cluster": "AcmeEffects", "table": "effects",
      "command": { "name": "StartEffect", "fields": { "Effect": "$value" } },
      "state": { "attribute": "ActiveEffect" } },
    { "canonical": "light.effectSpeed", "cluster": "AcmeEffects",
      "scale": { "canonical": [0, 100], "device": [1, 255] },
      "command": { "name": "SetSpeed", "fields": { "Speed": "$value" } } }
  ]
}
```

On a device that reports `ModelCode = 7`:

- the `Acme Strip` profile is selected, so `light.effect` offers `rainbow`, `fire`, `twinkle`, in that order;
- setting `light.effect` to `twinkle` invokes `AcmeEffects.StartEffect` with `Effect = 30`, the first value of the row, and no `Transition`, because the template omits that optional arg;
- `ActiveEffect` reports come back through the table, so `31` also reads as `twinkle`.

A device reporting `ModelCode = 8` gets the `Acme Bulb` profile, whose `effects` table offers only `fire`. A device reporting anything else gets no table fields and one `Profile` issue. `light.effectSpeed` is a `Binding` issue on a host that does not carry that field, and only that: the effect binding and both clusters still load.

## Validating a pack

Check the manifest against the schema with any 2020-12 validator. `ajv-cli` needs the draft named explicitly:

```bash
npx --yes ajv-cli@5 validate --spec=draft2020 -s src/Reeve.Plugins.Matter/VendorPacks/vendor-pack.schema.json -d pack.json
```

Strict validators warn about the union type in `command.fields` and `clear.fields`, whose values are a number, a string or a boolean. The schema is necessary but not sufficient, since it cannot see duplicate keys, lone surrogates or anything that depends on the ZAP files. The real validation is to serve the pack, add its URL to Vendor pack sources and read the Endpoints view:

1. the source row shows a pack name, a version and a fetch time, with no problems;
2. each cluster shows `Pack:`, the profile you expect and a `Planned:` list;
3. `Adapter: loaded`;
4. the canonical field is on the device, and reads `reported by the device` once the device has sent the state attribute.

A change is picked up at the next tick after the source falls due: up to 24 h for a source with no error, 15 min after a failure. The plugin reads the source list when the instance starts, so an edit applies the next time the instance starts, and the first pass then runs once the adapter session is up. The Refresh vendor packs action forces a pass at once.
