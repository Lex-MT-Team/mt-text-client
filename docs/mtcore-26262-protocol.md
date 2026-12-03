# MTCore 0.7.26262 — wire changes between 0.7.25589 and 0.7.26262

Reference for the vendor break between MTShared `0.7.25589` and `0.7.26262`. Every
statement below was read out of the two pinned assemblies with `ilspycmd -t <type>`
and diffed; the type names are exact. The client-side consequences are exercised by
`tests/MTTextClient.Tests/Unit/VendorWireLayoutUnitTests.cs`, which round-trips the
changed records through the vendor's own `Serialize`/`Deserialize` pair.

These tests prove the client's compiled surface and the pinned serializer agree
byte-for-byte. They do not prove a live core accepts the payload on their own.
The remaining live-wire question is recorded in §5; a live write probe against a
running 0.7.26262 core closes **one sub-case only** — an emulated order carrying
the appended limit block — and leaves signal sends, argument edits and venue
acceptance open. See §5 for the evidence and its limit.

---

## 1. `OrderRequestData` — one field retyped, one block appended

`MTShared.Network.OrderRequestData`

| Position | 0.7.25589 | 0.7.26262 |
|---|---|---|
| after `useReduceOnly` | `bool useOrderSizeAutoAdjustment` | `OrderAutoAdjustmentType orderAutoAdjustment` |
| after `stopLossSettings` | — | `OpenTradesLimitSettings openTradesLimitSettings` |

Both are `[NetworkField]` members, so both are on the wire.

* `orderAutoAdjustment` is written as `(byte)`, the same single byte the old `bool`
  occupied. The field's position and width are unchanged; the meaning is not. It is
  `[Flags] enum OrderAutoAdjustmentType : byte { MIN = 1, MAX = 2 }`, so `0` means
  "no auto-adjustment" and the old `false` decodes to the same zero byte. A core
  reading a client that never set the flag sees the same bytes as before.
* `openTradesLimitSettings` is a **length-prefixed block appended after**
  `stopLossSettings`: `Serialize` writes `array.Length` then the bytes, and
  `Deserialize` reads an `int`, and only when it is `> 0` reads that many bytes. The
  block is written unconditionally — switching the limit on does not change the
  payload length. `VendorWireLayoutUnitTests` asserts that directly.

`OpenTradesLimitSettings` does not exist in 0.7.25589. It is a struct of
`bool isOn`, `OpenTradesLimitScopeType scope` (`WITHIN_ALGORITHM`, `PER_SYMBOL`),
`int maxOpenTrades`, with `MIN_VALUE_OF_MAX_OPEN_TRADES = 1`,
`MAX_VALUE_OF_MAX_OPEN_TRADES = int.MaxValue` and a static `OFF`.

**Client consequence:** no client code sets `orderAutoAdjustment` or
`openTradesLimitSettings` (`grep -rn "AutoAdjustment\|autoAdjust" --include=*.cs`
finds no production site). Every order the client sends carries the appended block
with the **default struct**, not the vendor's `OFF` constant:

| | `isOn` | `scope` | `maxOpenTrades` |
|---|---|---|---|
| what the client sends | `false` | `WITHIN_ALGORITHM` (0) | `0` |
| vendor `OpenTradesLimitSettings.OFF` | `false` | `WITHIN_ALGORITHM` (0) | `1` |

`maxOpenTrades=0` is below the vendor's `MIN_VALUE_OF_MAX_OPEN_TRADES=1`. The block
is written unconditionally, so the core receives six suffix bytes either way; the
only open question is whether a 0.7.26262 core rejects `0` when `isOn` is false.
That question is the narrowed remaining live-wire question settled in §5 — the
broader item stays open. The appended block cannot be treated as an optional extension on
the core side.

## 2. `SignalData` — `orderLifetime` added

`MTShared.Network.SignalData` gains `[NetworkField] public int orderLifetime`
immediately after `price`, read as `reader.ReadInt32()` and written as
`writer.Write(orderLifetime)`. A signal sent without it decodes as `0`, which the
core has to interpret as "no lifetime override"; the client does not set it.

## 3. `NotificationCode` — one member appended

`ALGORITHM_OPEN_TRADES_LIMIT = 77` is appended after
`ERROR_VALIDATION_FAILED = 76`. No existing value moved, so a client that only reads
codes it knows stays correct; a core that sends 77 to a 0.7.25589 client would fall
through to the unknown-code path.

## 4. Unchanged

`MTShared.Network.NetworkMessageType` and `MTShared.Network.NetworkData` decompile
identically in both builds (`diff` empty). The message-type numbering did not shift
between 25589 and 26262 — unlike the 24637 → 25589 break, a stale client does not
mis-decode every message. What it does get wrong is the two records above, and only
for the payloads that carry them.

## 4a. The argument layer, against the previous pin (0.7.25949 → 0.7.26262)

The tree's previous pin was 0.7.25949 (PR #58), not 0.7.25589. Diffed the two pinned
`MTShared.dll` blobs (`ilspycmd -t <type>`, linux-x64, sha256 `9cfb…` → `0eea…`):

* `MTShared.Algorithms.OrderSizeSettings`: `bool toggle` → `OrderAutoAdjustmentType
  orderAutoAdjustment`. This is the `ORDER_SIZE` argument, so the change reaches the
  argument payloads, not only order requests. `OrderSizeSettings.Default` no longer
  assigns the field.
* `MTShared.Algorithms.ArgumentType.OPEN_TRADES_LIMIT_SETTINGS = 76` appended after
  `QUOTE_ASSET_VOLUME_FILTER = 75`.
* `MTShared.Algorithms.ArgumentName.OPEN_TRADES_LIMIT_SETTINGS =
  "openTradesLimitSettings"` added.
* `MTShared.NetworkDataList.COUNT` 405 → 406 (one class name appended).
* `MTShared.Algorithms.Argument()` — the parameterless constructor — is now
  `[Obsolete("Use Argument(string copyKey)", true)]`, so a caller that used it fails
  to compile rather than at runtime.

The client compiles against the 0.7.26262 surface and its unit tests pass, so the
compile-break is absorbed. The wire consequence of the `ORDER_SIZE` retype is not
exercised: no test sends an `ORDER_SIZE` argument edit to a live core.

## 5. What this does and does not establish

**Established — the emulated-order/core-parser sub-case is closed; the broader
live-wire item stays open.** A live 0.7.26262 core (build
`0.7.26262, source info:cs:26262, build date:2026-10-28 10:18:52`) accepted the
client's order request carrying the
appended block: an emulated `LIMIT ETHUSDT FUTURES 0.02 @ 3000` was placed,
acknowledged `NEW`, and cancelled to `CANCELED`. A core that rejected the appended
`openTradesLimitSettings` block would have failed the place. The failure path was
shown too — a below-minimum order was rejected by the core and surfaced as
`success:false`, not swallowed. Script `scripts/mcp_wire_probe.py`; output retained
with the release evidence (6 steps, 6 ok, 0 failed; re-run 2026-11-26 03:58 EET
against the same 0.7.26262 core).

Limit of that evidence: the order was **emulated**. No venue dispatch, no funds
moved. It proves the wire and the core parser, not venue acceptance.

**Still not established**

* Signal sends (`orderLifetime`) and `ORDER_SIZE` argument edits against the new
  layout. No live core has received either from this client.
* Runtime compatibility of the normalised `MTShared.dll` on macOS arm64 was an open
  item; a reviewer's osx-arm64 host ran the full suite seven times and the three
  `VendorWireLayoutUnitTests` passed in all seven, so the normalised arm64 blob loads
  and runs its serializer. (The archive ships an x64 blob whose PE machine field is
  rewritten to arm64; the re-pin normalises it the same way the 0.7.25949 pin did.)
