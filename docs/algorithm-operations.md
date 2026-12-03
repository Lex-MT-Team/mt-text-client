# Algorithm operations on a bench or a fleet

Operational rules that go with the type-coverage changes in this release. They
describe what the client can and cannot observe; they do not add a live write
path.

## Emulated rows

The client does not change the emulation flag of an algorithm. A row created
from a source or template keeps the source's `isEmulated` value, and the
public default remains `false`.

A bench proof that must not reach a venue therefore has to ask for emulation
explicitly and then read the persisted value back:

```
mt_algos_create profile=<bench-profile> source_algo_id=<id> \
  new_name="VA probe" overrides_json={"isEmulated":true,"autoStart":false} \
  no_dry_run=true confirm=true
```

Read the row back with `mt_algos_list` / `algos list` and compare
`name`, `signature`, `groupType` and the `isEmulated` argument in
`argsJson`. A create is not proof that the core stored the intended row: the
core may accept the SAVE and normalise a field. The probe fails on a persisted
mismatch, not merely on a non-zero process exit.

Keep `autoStart=false` on VG/AG rows. A group row that starts itself can place
orders from a bench before the operator has read the row back.

## Group children are runtime-only

A Vector Group (`VG`), Averages Group (`AG`), Shot Detect Group (`BG`) or Depth
Shots Group (`DG`) row is the parent. The core creates its child algorithms at
runtime; they are not a second set of rows in the client's algorithm store.
`algos list` and `algos get` show the parent. There is no client command that
enumerates the children of a running group, and the client does not pretend
there is one.

To inspect children:

* read the core's own log for the child ids and their `ownerId` (the parent
  id);
* read `algorithms.config` from the core's data directory and match
  `ownerId`/parent id;
* use the core UI if the operator has it open.

Do not build a fleet procedure that assumes `algos stop <child-id>` is the way
to stop a group. Stop the parent; the core stops its children.

## Trade-latency auto-stop on AG children

This is a core-side rule, not a client default: an AG child stops itself when
its measured trade latency exceeds `stopIfTradeLatencyGreaterThan`. A measured
case in the type-coverage session stopped at **1082 ms**.

An operator who sees AG children disappear from a running group should check
the AG row's `stopIfTradeLatencyGreaterThan` argument first. Either raise the
threshold for that row (on a bench, with the core's own defaults in mind) or
accept the stop. The client reports the parent as running; it does not invent
a child list or a "stopped by latency" state it cannot read.

## Type and display-name contract

* `name` is the core type name (`Vector`, `Vector Group`, `Averages`, …). It
  is what the core switches on to instantiate the algorithm.
* The operator's label is stored in `description` (and in the existing `info`
  argument when the row has one). `list`, duplicate detection and `rename`
  read that label.
* `VA`/`VG` (Vector), `AV`/`AG` (Averages), `BA`/`BG` (Shot Detect) and `DG`
  (Depth Shots) are mapped. `DSG` remains a legacy scanner alias.
* A group type that has both a single and a group signature requires an
  explicit `signature`; `signature_required` is returned before the scan. A
  signature belonging to another type is `signature_invalid`.
* `mt-algo-*` strings and flag-shaped labels are reserved and are rejected as
  user labels.

## Bench proof checklist

1. Start the core on the bench profile against the release being tested.
2. Connect the client; confirm `mt_status` reports the expected core build
   (`0.7.26262` for this release).
3. Create the four emulated rows (VA, VG, AV, AG) with explicit `signature`,
   `overrides_json={"isEmulated":true,"autoStart":false}` and unique
   `multiOrdersJoinKey` values for AV/AG.
4. Read each row back and compare `name`, `signature`, `groupType`,
   `isEmulated` and `autoStart` against the request.
5. Record one negative control (a wrong preset or an unknown signature) and
   confirm the create is refused before SAVE.
6. Do not start a live-licence algorithm as part of the proof. A trigger test
   is a separate, explicitly approved step.
7. Keep the readback output, the core log lines and the client version in the
   release evidence.
