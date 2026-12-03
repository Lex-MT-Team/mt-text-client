# Tool contracts — confirmation, preview and immediate action

Checked against the running catalog (`tools/list`: 278 tools, 54 confirm-gated;
265 command-surface tools plus 13 read-only diagnostic tools), the
dispatcher in `MCP/McpServer.cs`, and `ConfirmGateUnitTests` (absent, false and non-boolean
all rejected).

## Confirmation model

`confirm` is declared in the tool's `inputSchema.required` for every gated tool, and the
dispatcher runs `ConfirmGate.RejectIfMissing` before the handler. Three states:

| `confirm` | What the dispatcher does | State change |
|---|---|---|
| absent | JSON-RPC error `-32602` from `ConfirmGate`; the handler never runs | none |
| `false` | JSON-RPC error `-32602` from `ConfirmGate` (false is treated exactly like absent) | none |
| `true` | the handler executes and reports the resulting state | yes |

Preview is a separate, CLI-layer surface: commands asked to act without `--confirm`
print the plan and say so (for example `orders set-position-mode` returns
"Re-run with --confirm"). MCP callers get the gate error, not a preview document.

Confirmation is a dispatcher-level gate, not a per-tool convention: adding a tool with
`confirm` required is enough to be gated, and a tool that omits it acts immediately.

## Gated tools (54)

| Tool | Area | Contract |
|---|---|---|
| `mt_alerts_delete` | Alerts | Delete alert(s) by id, or delete ALL alerts on the profile. Requires confirm=true. |
| `mt_alerts_set_running` | Alerts | Start (running=true) or stop (running=false) alert(s). Requires confirm=true. |
| `mt_algos_bulk_edit` | Algorithms | Fan a single field-level mutation across many algorithms in one call. Filter selects which algos (by ids, group_id, or all). Mutation is one of: whitelist_add (array of symbols to append to each algo's whiteList parameter), whitelist_remove (array of symbols to drop), or set (an object of {paramKey: newValue} pairs). Without confirm=true the response is a DRY RUN preview showing per-algo current → proposed diffs and any warnings (schema_mismatch, blacklist_conflict, no_change). With confirm=true each affected algo is SAVE-dispatched individually; failures DO NOT abort the batch — every row's success/error is surfaced in partial_result. |
| `mt_algos_create` | Algorithms | Create a new algorithm on a target profile by cloning a source algorithm's argsJson and applying user overrides on top. Creation is clone-from-source: either pin an explicit source_algo_id, or specify algo_type to auto-discover a matching algorithm on the target profile (optionally filtered by preset_name=signature). The source algorithm's argument template is cloned verbatim, with caller-supplied overrides applied on top — so any new vendor fields flow through without an MCP-side update. The arguments sent to Core contain only real algorithm parameters (no client-side metadata), so the created algorithm is startable on MTCore 0.7.24554. DRY-RUN by default (omit no_dry_run to preview); commit requires no_dry_run=true AND confirm=true. |
| `mt_algos_delete` | Algorithms | Delete an algorithm (requires confirm=true) |
| `mt_algos_delete_group` | Algorithms | Delete an algorithm group (requires confirm=true) |
| `mt_algos_import_json` | Algorithms | Direct inline JSON paste (automation-friendly form; avoids the clipboard-file hop). Same edge-case pre-flight as mt_algos_paste_from_clipboard. The 'path' argument: when path is provided, the payload is read from that file instead of taken from the 'payload' arg. |
| `mt_algos_paste_from_clipboard` | Algorithms | Read the clipboard JSON, run cross-exchange pre-flight, and paste the algorithm onto the destination profile. Without confirm=true, returns a DRY RUN preview listing every detected edge case (symbol mismatch, market change, duplicate, blacklist conflict). override_symbol / override_market let the caller force the paste past a known mismatch. Schema-version-mismatched payloads are REJECTED before any wire call. |
| `mt_algos_start_all` | Algorithms | Start all algorithms (requires confirm=true). Bulk operation: starts every algo on the target server. |
| `mt_algos_stop_all` | Algorithms | Stop all algorithms (requires confirm=true). Bulk operation: stops every running algo on the target server. |
| `mt_autostops_add` | Auto-stops | Create a new balance auto-stop (AutoStopOnBalanceData). Created disabled — call mt_autostops_start to activate. Sends AUTO_STOP_REQUEST(AddRequest) to Core. |
| `mt_autostops_delete` | Auto-stops | Remove a balance auto-stop filter at the given index. |
| `mt_autostops_edit` | Auto-stops | Mutate an existing balance auto-stop by its mt_autostops_list index. Only the fields you pass are updated. Sends AUTO_STOP_REQUEST(UpdateRequest). |
| `mt_autostops_start` | Auto-stops | Enable one balance auto-stop by list index, or all if index is omitted. Sends AUTO_STOP_REQUEST(RunRequest). |
| `mt_autostops_stop` | Auto-stops | Disable one balance auto-stop by list index, or all if index is omitted. Sends AUTO_STOP_REQUEST(StopRequest). |
| `mt_blacklist_add` | Blacklist | Add an item to the blacklist. type=market needs market_type only; type=quote needs market_type+quote_asset; type=symbol needs market_type+quote_asset+symbol. Requires confirm=true. |
| `mt_blacklist_remove` | Blacklist | Remove an item from the blacklist. type=market needs market_type only; type=quote needs market_type+quote_asset; type=symbol needs market_type+quote_asset+symbol. Requires confirm=true. |
| `mt_core_advanced_restart` | Core administration | Composite restart that combines update behaviour with cache-clearing in one cycle. Mirrors vendor BotClient's CommandAdvancedRestart (single CORE_ADVANCED_RESTART payload carrying a CoreServiceCommand HashSet). Use when a feed wedge AND archive staleness need to be cleared in one operator action — saves two separate restart cycles. Requires --confirm. |
| `mt_core_clear_archive` | Core administration | Restart core and clear archive data (requires --confirm) |
| `mt_core_clear_orders` | Core administration | Restart core and clear orders cache (requires --confirm) |
| `mt_core_restart` | Core administration | Restart the trading core server (requires --confirm). Recovery is observed for --wait seconds (default 12, max 120); a timeout means 'recovery not observed yet', not 'the core crashed'. |
| `mt_core_restart_update` | Core administration | Restart the core with software update (requires --confirm) |
| `mt_core_shutdown` | Core administration | Send a service command to MTCore (shutdown or restart). Requires confirm=true. |
| `mt_fleet_disconnect` | Fleet | Disconnect from ALL servers at once (requires confirm=true). Fleet-wide operation. |
| `mt_fleet_set_margin_type` | Fleet | Apply a CROSS/ISOLATED margin-type change to <symbol> across the entire fleet (or a filtered subset). WITHOUT confirm=true the response is a DRY RUN preview: per-profile current_margin (where observable), proposed_margin, would_change flag, and any skip_reason (disconnected, symbol_not_in_pair_cache). Touches venue-side state on commit and is only reversible by another call — the dry_run contract is the safety boundary. |
| `mt_folders_add` | Folders | Add a new known folder name. Idempotent: adding an existing folder is a no_change. |
| `mt_folders_delete` | Folders | Delete a folder from folders.json. WARNING: if any profiles are still in this folder they become ORPHAN (their Folder field still references the now-deleted name). Use mt_profiles_move to re-bind them first. |
| `mt_folders_edit` | Folders | Rename a folder. Renames the entry in folders.json AND cascades the rename to every profile currently in that folder (profiles.json is rewritten). |
| `mt_orders_close_by_tpsl` | Orders & positions | Close a position using TPSL mechanism (requires --confirm). The order_type argument (MARKET\|LIMIT) selects whether the closing leg is filled at market (default) or as a LIMIT order at the last price. |
| `mt_orders_reset_tpsl` | Orders & positions | Clear BOTH take-profit and stop-loss on a position (requires confirm=true). Returns the affected position and the observed remaining legs. When the TPSL book cannot be read back in this session the result is explicitly acknowledgement-only, not confirmed removal. |
| `mt_orders_set_leverage_buysell` | Orders & positions | Set different buy and sell leverage for an asset (Bybit split leverage). Requires confirm=true. |
| `mt_orders_set_multiasset` | Orders & positions | Enable or disable multi-asset margin mode. Requires confirm=true. |
| `mt_orders_update_tpsl` | Orders & positions | Update Take-Profit / Stop-Loss on an active order or open position. Identifies the position by symbol + side + market + position_side. Pass take_profit_percent and/or stop_loss_percent as positive percentages from entry; omit to leave that side disabled. trailing_spread (optional) attaches a trailing stop on the SL leg. Requires confirm=true — this mutates open position state. |
| `mt_profile_settings_delete` | Profile settings | Delete one or more profile-settings keys. Accepts a single comma-separated 'keys' string. Edge cases: not_found surfaces as a structured top-level error when ALL keys are absent; if some keys exist and others don't, the present ones are deleted and the absent ones surface in NotFound. |
| `mt_profile_settings_update` | Profile settings | Update one or more profile settings on the connected MTCore. updates_json is a flat JSON object mapping setting keys to string values, e.g. {"BlackList.FirstInitialization":"1","NewListedMarket.AddToBlacklistEnabled":"1"}. Setting values are always strings on the wire; numbers and booleans must be quoted. Some keys (e.g. blacklist arrays) require typed-object JSON values — see mt_blacklist_* tools. Some changes require a Core restart to take full effect (this is reported in the tool response). Requires confirm=true. |
| `mt_profiles_add` | Server profiles | Add a new profile to profiles.json. Required: name, address, port, token, exchange. Optional: folder (must already exist via mt_folders_add). Idempotent on name: duplicate names refused. |
| `mt_profiles_delete` | Server profiles | Remove a profile from profiles.json. Surfaces 'not_found' if the name doesn't exist. |
| `mt_profiles_edit` | Server profiles | Edit a profile by name. Pass any subset of --address / --port / --token / --exchange / --folder / --rename. Empty mutation block = no_change. |
| `mt_profiles_import_csv` | Server profiles | Bulk-import profiles from a CSV file. CSV must declare a header row with at minimum the columns: name, address, port, token, exchange. Optional column: folder. Duplicate names and parse errors (bad port / unknown exchange) surface per-row in the response; the operation is additive (existing profiles are not touched). |
| `mt_profiles_move` | Server profiles | Move a profile to a different folder. The destination folder must already exist (use mt_folders_add to create it first); empty 'folder' moves the profile to root. |
| `mt_settings_set` | Settings | Set a profile setting (requires confirm=true) |
| `mt_tpsl_cancel` | TP/SL | Cancel a TPSL (Take Profit / Stop Loss) position by ID. Requires an active TPSL subscription (call mt_tpsl_subscribe first). The id can be obtained from mt_tpsl_list. Requires confirm=true. |
| `mt_tpsl_cancel_many` | TP/SL | Cancel multiple TPSL positions by ID. Loops the existing single-item cancel wire method; per-ID results are returned in the response so a single bad ID doesn't abort the rest. Auto-primes the TPSL cache so per-ID lookups find the full vendor payload (server binds by full identity tuple, not just id). Requires confirm=true. |
| `mt_tpsl_join` | TP/SL | Join multiple TPSL (Take Profit / Stop Loss) positions into a single position. Requires an active TPSL subscription and at least 2 valid tpsl_ids (see mt_tpsl_list). Requires confirm=true. |
| `mt_tpsl_panic` | TP/SL | Immediately MARKET-close the position underlying the named TPSL. Looks the TPSL up in the local store (requires an active TPSL subscription) and routes through ClosePositionByTPSL with OrderType=MARKET. Requires confirm=true. |
| `mt_tpsl_panic_many` | TP/SL | Bulk panic-close: MARKET-close each named TPSL's underlying position. Loop wrapper with per-ID results. Auto-primes the TPSL cache so per-ID lookups resolve. Requires confirm=true. |
| `mt_tpsl_split` | TP/SL | Split a TPSL (Take Profit / Stop Loss) position into two halves. WITHHELD on Core builds that are not on the proven-safe list: on the tested build this request deletes the TPSL entry without creating protected parts, so the position is left with no take-profit and no stop-loss. The call returns protection_unsafe and sends nothing. Requires an active TPSL subscription and a valid tpsl_id (see mt_tpsl_list). Requires confirm=true. |
| `mt_tpsl_split_many` | TP/SL | Split multiple TPSL positions, one wire call per ID, with one outcome per input (duplicate IDs are dispatched once). WITHHELD as a whole on Core builds that are not on the proven-safe list — nothing is sent and the call returns protection_unsafe, because on the tested build a split deletes protection without creating parts. Requires confirm=true. |
| `mt_vault_delete_profile` | Vault | Permanently delete an API profile from HashiCorp Vault (KV v2 destroy-all-versions). Requires confirm=true. |
| `mt_watchdog_token_update` | Watchdog | [PLACEHOLDER — NOT AVAILABLE] Intended to update the watchdog client token used to authenticate against a watchdog session. status: placeholder — not operational in the current deployment. Requires a watchdog-mode MTCore instance and a client-side watchdog connection that is not yet implemented in this build. Calling this tool returns isError=true with code 'not_implemented'. See docs/watchdog-integration.md for the planned design. |
| `mt_whitelist_add` | Whitelist | Add ONE typed whitelist entry. type=symbol needs market+quote+symbol; type=quote needs market+quote. If the entry is already present the call is a no-op (already_present warning). For type=symbol the tool also warns when the value isn't in the destination's ExchangeInfoStore pair cache (not_tradable). |
| `mt_whitelist_bulk_add` | Whitelist | Add MANY whitelist entries in one call. For type=symbol, the (market, quote) prefix is constant and 'symbols' is a comma-separated list; for type=quote, 'quotes' is a comma-separated list of quote assets under the given market. Items already present surface as already_present warnings; for type=symbol any item not resolvable on the exchange surfaces as not_tradable (item still lands; MTCore decides at order-place time). |
| `mt_whitelist_bulk_remove` | Whitelist | Remove MANY whitelist entries in one call. Items not present surface as not_found warnings; an all-not-found call fails with a structured error. |
| `mt_whitelist_remove` | Whitelist | Remove ONE typed whitelist entry. Removing a value that isn't present surfaces a structured 'not_found' error. |

## Command-level optional confirm (18)

These tools expose `confirm` as an optional schema property and check it inside
their command, not in `ConfirmGate`; they are neither registry-gated nor part of
the no-confirm 206. The set includes `mt_fund_transfer`, `mt_orders_place`,
`mt_orders_close`, `mt_orders_cancel`, `mt_algos_copy`, `mt_config_restore`,
`mt_import_v2`, and the other names pinned by `ConfirmationTierTests`.

## No-confirm tools (206: 193 command-surface + 13 diagnostics)

These command-surface tools carry no `confirm` argument. The 13 read-only
diagnostic tools are documented in the companion guide and are not part of the
command surface. That is the current gate surface, not a
read-only guarantee: the gate covers 54 tools and does not cover every mutation.
Verified no-confirm state-changing tools include:

| Tool | Effect |
|---|---|
| `mt_algos_batch_start` / `mt_algos_batch_stop` | Start or stop matching algorithms across servers |
| `mt_triggers_save` / `mt_triggers_delete` | Create or delete a trigger action |
| `mt_triggers_start` / `mt_triggers_stop` / `mt_triggers_start_all` / `mt_triggers_stop_all` | Start or stop triggers |
| `mt_orders_join` / `mt_orders_split` / `mt_orders_move_batch` | Join, split or move orders |
| `mt_vault_store_profile` | Write exchange credentials to Vault |

A caller must not treat "ungated" as "read-only". Until a tool is gated, authorize
it explicitly at the caller and read the state back before retrying. `mt_orders_split`
and `mt_orders_join` also have no order-level split/join guard; the request goes
straight to Core. Closing this gap is an open owner decision; this release does
not label those tools as safe exemptions.

### Command-surface prefix inventory (211 = 193 no-confirm + 18 command-level)

The 13 read-only diagnostic tools are not included in this table.

| Prefix | Count |
|---|---|
| `mt_account_*` | 6 |
| `mt_alerts_*` | 7 |
| `mt_algos_*` | 28 |
| `mt_autobuy_*` | 8 |
| `mt_autostops_*` | 3 |
| `mt_blacklist_*` | 1 |
| `mt_buylimit_*` | 1 |
| `mt_config_*` | 3 |
| `mt_connect_*` | 1 |
| `mt_connection_*` | 3 |
| `mt_core_*` | 5 |
| `mt_deposit_*` | 2 |
| `mt_disconnect_*` | 1 |
| `mt_dust_*` | 2 |
| `mt_events_*` | 2 |
| `mt_exchange_*` | 10 |
| `mt_fleet_*` | 12 |
| `mt_folders_*` | 1 |
| `mt_fund_*` | 1 |
| `mt_funding_*` | 1 |
| `mt_graphtool_*` | 5 |
| `mt_import_*` | 4 |
| `mt_livemarkets_*` | 3 |
| `mt_market_*` | 1 |
| `mt_marketdata_*` | 16 |
| `mt_metrics_*` | 1 |
| `mt_monitor_*` | 6 |
| `mt_notifications_*` | 8 |
| `mt_orders_*` | 20 |
| `mt_perf_*` | 4 |
| `mt_profile_*` | 2 |
| `mt_profiles_*` | 1 |
| `mt_profiling_*` | 2 |
| `mt_rate_*` | 1 |
| `mt_reports_*` | 13 |
| `mt_settings_*` | 5 |
| `mt_signals_*` | 1 |
| `mt_status_*` | 1 |
| `mt_subscriptions_*` | 1 |
| `mt_tpsl_*` | 3 |
| `mt_triggers_*` | 9 |
| `mt_use_*` | 1 |
| `mt_vault_*` | 3 |
| `mt_watchdog_*` | 1 |
| `mt_whitelist_*` | 1 |

## Behaviour that help must state (verified in code)

| Topic | Verified contract | Evidence |
|---|---|---|
| `use` vs `connect` | `connect <profile>` creates (or recreates) a connection; `use <profile>` only switches the active context and cannot create one | `Commands/ConnectionCommands.cs` `ConnectCommand` / `UseCommand` (`_manager.SwitchTo`) |
| Tags | Tags live on the connection's profile (`conn.Profile.Tags`) and die with the connection, so they are per-connection, not per-server | `Commands/ConnectionCommands.cs` `TagCommand` |
| Position mode | `orders set-position-mode` needs `--confirm`; on per-symbol exchanges the account-wide call is redirected to the symbol-keyed tool | `Commands/OrdersCommand.cs` `SetPositionMode`, "Per-symbol exchanges: redirect to the symbol-keyed tool" |
| Trading performance | `perf subscribe` opens the stream; `perf list` is the read path and returns whatever the subscription has delivered | `Commands/PerformanceCommand.cs` |
| Named report sets | Stored report sets are process-local (`ConcurrentDictionary` in memory) — a restart drops them; they are not files on the Core | `Core/ReportStore.cs` |
| Signals | `signals send` submits a signal to MTCore; it is not an order and does not place one — execution depends on the Core-side algorithm | `Commands/SignalsCommand.cs` |
| Order identity | `orders cancel` / `orders move` take the client order ID the client submitted, never a venue fill id; a fill id is only reported when Core returns one | `Commands/OrdersCommand.cs` usage lines |
| Algorithm clipboard | The supported transfer pair is `algos copy-to-clipboard <id>` → `algos paste-from-clipboard`; it is a file-backed clipboard, not the OS clipboard | `Commands/AlgosCommand.cs` "File-backed Clipboard" |
| Profile import | `profiles import-csv <path>` imports the client's own CSV profile list; it is not the native configuration importer and does not read a native export | `Commands/ProfilesCommand.cs` |
| TP/SL report coverage | The TPSL report covers booked TP/SL entries; a direct close remains a separate, supported action | `Commands/TPSLCommand.cs` report path |

## Alert field choices and result flags

`mt_alerts_save` advertises its accepted choices in the schema as `enum` values —
`market_type` (`FUTURES`, `SPOT`), `condition_type` (`CROSSING`,
`PERCENTAGE_CHANGE`, `VALUE_CHANGE`), `direction` (`BOTH`, `UP`, `DOWN`) and
`repeat_type` (`ONLY_ONCE`, `EVERY_TIME`) — while the handler keeps accepting the
inputs it always accepted (`Enum.TryParse` is case-insensitive, and unknown text
still fails with `invalid condition_type`).

Alert mutations return `ok` and `success`, and both carry the same value: the
vendor reply is classified with `VendorReply` before either flag is set, so a reply
that cannot prove completion yields `ok=false`, `success=false`, `outcome` and an
`error` code instead of a bare `ok=true`.

## Order and protection identity

* `mt_orders_place` reports the order id the Core acknowledged for the request it
  submitted. It never synthesises a fill id: a fill id appears only when Core
  reports one, so "submitted" and "confirmed by the venue" stay distinct.
* `mt_tpsl_*` reports cover booked TP/SL entries. A direct close
  (`mt_orders_close`) is a separate, supported action and is not counted as
  protection.
* The supported clipboard transfer pair is `mt_algos_copy_to_clipboard` →
  `mt_algos_paste_from_clipboard`, a file-backed clipboard in the client home.
* Profile import is the client's own CSV (`mt_profiles_import_csv`); the native
  configuration importer reads a different file, and a raw export is not accepted
  by `import-csv` — the mismatch is a feature decision, not a bug to paper over.

## Algorithm start prerequisites

`mt_algos_start` now returns a `prerequisites` object: `symbolResolved`,
`marketResolved`, `scannerGroup`, `ready`, `blockers`, `notes`. A trading
algorithm with an unresolved symbol or market is reported as not ready; scanner
groups are exempt (their parent row legitimately stays unresolved). Filter
binding is reported as unknown because the algorithm row on this wire revision
does not carry it.

The "stop unknown id" failure was not reproducible on the test deployment and is
recorded as unreplicated rather than fixed by guesswork.
