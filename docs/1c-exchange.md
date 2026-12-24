# 1C exchange — API and behaviour

PunchServer exchanges data with the company's 1C:Enterprise base through the 1C HTTP service
`punch`. 1C owns the reference data. Punch receives organisations, employees, schedule templates,
schedules, absence types, absences and holidays from 1C. It sends punches and the outcome of the
variance review (overtime and lateness hours) back.

## Transport

- Base URL: the address of the published 1C service, for example `http://1c-host/base/hs/punch`. It
  is set on the Punch settings page. The 1C publication runs under a fixed 1C user, so Punch sends no
  credentials. Restrict the publication to the Punch server's address on the web server side.
- JSON, UTF-8, camelCase keys.
- Dates are `YYYY-MM-DD`. Date-times are `YYYY-MM-DDTHH:mm:ss` in **local Tbilisi time**, with no
  offset and no `Z`.
- While the start date is empty in 1C, every endpoint except `/settings` answers
  `409 {"error":"exchange_disabled","message":"…"}`. A bad request body answers
  `400 {"error":"bad_request","message":"…"}`.

## Endpoints

### GET /settings

```json
{"enabled": true, "startDate": "2027-01-01", "lockDate": "2026-12-31",
 "syncFrom": "2027-01-01", "syncTo": "2027-02-28", "loadPhotos": true,
 "serverTime": "2027-01-10T09:15:00"}
```

- `enabled`: whether the 1C start date is set.
- `startDate`: nothing earlier than this date is accepted or synchronised.
- `lockDate`: the last closed (payroll-locked) day. Punch should not let users edit adjustments up to
  and including this date.
- `syncFrom` / `syncTo`: the overwrite window for schedules and absences. It runs from the later of
  `startDate` and the day after `lockDate`, to the end of next month.
- `loadPhotos`: whether to include `photo` in punches.

### GET /organizations

```json
{"organizations": [{"code": "000000001", "taxId": "123456789", "name": "NRG LLC"}]}
```

These are the organisations of the transferred employees.

### GET /employees

```json
{"employees": [{"code": "000000123", "personalId": "01001012345", "fullName": "Giorgi Beridze",
  "birthDate": "1990-05-26", "gender": "male", "phone": "+995…", "email": "…",
  "organizationCode": "000000001", "position": "Storekeeper",
  "hireDate": "2021-03-01", "dismissalDate": null, "vacationLeft": 12}],
 "problems": [{"code": "000000456", "fullName": "…", "personalId": "", "reason": "empty_personal_id"}]}
```

- The list holds only employees ticked «send to Punch» in 1C and hired as of today.
- An employee missing from the list is to be made **inactive** in Punch. Never delete one: punch
  history hangs on them.
- `code` is the 1C employee code. Store it in `Employee.TimesheetNumber`: every existing employee
  already has the correct code there. It is the link between the systems.
- 1C sends two-part names as Name Surname. Punch stores them as Surname Name.
- These fields overwrite Punch's values: name, personal ID, birth date, phone, e-mail, organisation,
  position, hire and dismissal dates. Gender is passed for information.
- These stay Punch's own fields: photo, kiosk code (`UniqueId`), pay type, kiosk note, department,
  sub-department.
- `vacationLeft` is the annual paid leave left for the current year, as computed by 1C. It is `null`
  when 1C has no norm for the employee. Show it instead of Punch's own balance.
- `problems` lists employees 1C could not send: an empty personal ID, or the same personal ID on two
  ticked employees. Show them on the sync page.

### GET /schedule-templates

```json
{"templates": [{"code": "000000005", "name": "დღე 9-18", "type": "day", "supplementary": false}]}
```

- On the first sync, match existing Punch templates by name, ignoring case and surrounding spaces.
  Store the code on a match. Create a template when nothing matches.
- Never delete unmatched old templates: past schedules refer to them.

### GET /schedules?from=YYYY-MM-DD&to=YYYY-MM-DD

```json
{"from": "2027-01-01", "to": "2027-02-28",
 "schedules": [{"employeeCode": "000000123", "date": "2027-01-04", "templateCode": "000000005",
   "type": "day", "start": "2027-01-04T09:00:00", "end": "2027-01-04T18:00:00", "breakMinutes": 60}]}
```

- One item is one schedule on one day. A night shift is one item on its start day, whose `end` is on
  the next day.
- A day may hold several items.
- **Full replace:** for every transferred employee, delete Punch's schedules inside the returned
  `from..to` and insert the returned ones. Each becomes a one-day schedule: `StartDate = EndDate = date`,
  `Days = [weekday of date]`, the shift times from `start` and `end`, and the break.
- `from` is clamped to `syncFrom`. Without parameters the window itself is returned.

### GET /absence-types

```json
{"types": [{"code": "-1", "name": "ანაზღაურებადი შვებულება", "abbreviation": "შ", "kind": "vacation",
  "paid": true, "reducesVacationBalance": true}]}
```

- `kind` is `vacation`, `absence` or `sick`.
- These map to Punch vacation types: match by name on the first sync, then by code.

### GET /absences?from=&to=

```json
{"from": "2027-01-01", "to": "2027-02-28",
 "absences": [{"employeeCode": "000000123", "typeCode": "-1", "startDate": "2027-01-10",
   "endDate": "2027-01-14", "days": 5}]}
```

Full replace inside `from..to`, the same as schedules. Leave, sick leave and absences all become
Punch vacations of the matching type.

### GET /holidays?from=&to=

```json
{"from": "2027-01-01", "to": "2028-12-31", "holidays": ["2027-01-01", "2027-01-02", "2027-01-07"]}
```

- 1C has dates only.
- **New date:** reuse the previous name for the same month and day or use «უქმე დღე» when no
  match exists. Copy the previous year's kiosk design for that date, if available. For moving holidays, select the previous year's
  occurrence using **Copy kiosk design from** in Edit Holiday.
- **Existing date:** keep its name and kiosk design (HR edits them in Punch).
- **Date missing from the returned range:** delete the holiday.
- Without parameters the range runs from the start of this year to the end of next year.

### POST /punches

```json
{"punches": [{"id": "1543", "employeeCode": "000000123", "time": "2027-01-04T08:57:12",
  "type": "in", "createdAt": "2027-01-04T08:57:13", "updatedAt": null, "manual": false,
  "edited": false, "autoPunchOut": false, "comment": null,
  "photoUrl": "http://punch-host:5067/punch_images/7_20270104_085712.jpg",
  "deleted": false, "photo": "<base64 jpeg, only when loadPhotos>"}]}
```

Answer:

```json
{"results": [{"id": "1543", "accepted": true},
             {"id": "1544", "accepted": false, "reason": "unknown_employee"}]}
```

- `id` is Punch's punch ID, as a string. Sending the same ID again overwrites the 1C record, so
  resending is safe.
- **Send** every punch dated from `startDate` that is new or changed since it was last accepted.
- **Deleted punch:** send it again with `deleted: true`.
- `employeeCode` is the employee's `TimesheetNumber`.
- **Rejection reasons:** `bad_id`, `bad_time`, `bad_type`, `before_start_date`, `unknown_employee`,
  `write_failed` (with `message`).
- **Retry:** a rejected punch is retried only after it changes. Show rejections on the sync page.
- **Closed month:** a punch there is accepted and stored, but 1C does not change its timesheet.

### Monthly ReSync

Admins can use Settings > 1C exchange > ReSync to 1C after a schedule was deleted and
recreated between pulls. Select a month, optional organisation, department or employee,
and punches and/or adjustments. Preview reads only GET /settings and local data.
Confirmation queues an in-memory job; keep the service running. Refresh the page to
check the latest 30 runs (including up to 20 rejection examples per run).

The worker rereads settings and rebuilds the selection before posting. A changed
fingerprint cancels a manual run. No schedule import, deletion messages or clearing
of previous sync state occurs. Replays reuse punch IDs and employee/day adjustment
keys, skip closed and pre-start dates, and include the following morning's Out for
month-end overnight schedules. Adjustments use their recorded date. Missing timesheet
numbers are skipped. Unconfirmed includes unanswered and unsent items on partial failure.
Acceptance acknowledges storage; verify that 1C also reapplies the values to its timesheet.

Optional nightly replay is off by default. With exchange enabled, the worker attempts
both types once during 02:00-02:59 Tbilisi time for the current calendar month's open
dates. There is no catch-up outside that hour. Use manual ReSync after a missed or failed run.

### POST /adjustments

```json
{"adjustments": [{"employeeCode": "000000123", "date": "2027-01-04",
  "overtimeHours": 2, "lateHours": 0, "deleted": false}]}
```

Answer: `{"results": [{"employeeCode": "…", "date": "…", "accepted": true}]}`.

- One item is the hour adjustment of one employee for one day (Punch keeps at most one).
- **Values:** whole hours, 0–99.
- **Changed or deleted adjustment:** send it again. Deleted means `deleted: true`, and 1C clears that
  day's overtime and lateness.
- **Rejection reasons:**
  - `bad_date`, `before_start_date`, `unknown_employee`, `bad_hours`, `write_failed`;
  - `period_locked`: the day is on or before `lockDate`;
  - `no_schedule`: 1C has no schedule on that day; HR adds one in the timesheet, after which Punch
    resends.

## Behaviour on the Punch side

- **Settings page, section «1C»:**
  - "exchange enabled" switch and 1C base URL;
  - sync interval in minutes (default 15);
  - «Sync now» button;
  - last run time and result;
  - lists of employee problems and rejected punches and adjustments.
- **Switch off** (default): Punch works exactly as today. All editing screens and the Excel export
  stay.
- **Switch on:**
  - every interval, pull settings, organisations, employees, templates, schedules, absence types,
    absences and holidays, in this order, then push punches and adjustments;
  - fields that come from 1C become read-only on the screens for employees, schedules, schedule
    templates, holidays, vacation types and vacations;
  - the leave balance shown is 1C's `vacationLeft`.
- The in/out decision, variance, auto punch-out, reports and the kiosk API do not change. They read
  the same tables, which the sync fills.
- The Android kiosk does not change.

## Implementation in Punch

### Settings

For the first rollout, save the 1C base URL with the exchange switched off. Once 1C has set its
start date, open **Settings > 1C exchange > Preview First Sync**. An administrator can review
the proposed changes and sync issues. The preview pulls from 1C into an in-memory copy and does
not send punches or adjustments. Create a fresh backup in **System Health** before enabling the
exchange. The live sync reads fresh data from 1C, so run the preview again if the source data changes.

Settings page, tab «1C exchange» (Admin only). Stored in `AdministrationSettings`:

| Field | Meaning |
|---|---|
| `OneCExchangeEnabled` | The switch. Off by default. |
| `OneCBaseUrl` | Base URL of the 1C service; required to switch the exchange on. |
| `OneCSyncIntervalMinutes` | Minutes between runs; default 15, minimum 1. |
| `OneCPhotoBaseUrl` | Optional address of Punch as 1C sees it, used for `photoUrl`. Empty: `http://<machine name>:<Server:HttpPort>`. |

Switching the exchange on, or «Sync now», wakes the worker at once.

### Where things live

- `Services/OneCExchangeService.cs`: one run, in the order above.
- `Services/OneCExchangeWorker.cs`: `OneCExchangeWorker` (a `BackgroundService`) checks every 30 seconds and
  runs when the interval has passed or a run was requested; it is a single loop, so runs never overlap.
  After a run it syncs the logins of the employees the run created, changed or deactivated.
- `Services/OneCExchangeContracts.cs`: request and response bodies. `Services/OneCTime.cs`: date formats and the
  time-zone check.
- `Services/OneCExchangeGuard.cs`: `OneCExchangeState` (views) and the `BlockedWhileOneCExchangeOn` action filter.
- LiteDB collections:
  - `oneCSyncStatus`: one document with the last run (times, result, error, the settings 1C returned,
    the employee `problems`, and what Punch could not apply);
  - `oneCPunchSync`: one document per punch id with the hash of the last payload sent, whether 1C accepted it,
    the rejection reason, the last payload sent and the last payload 1C accepted;
  - `oneCAdjustmentSync`: the same per employee and day (`<employeeId>|yyyy-MM-dd`).
- Link codes: `Organisation.OneCCode`, `ScheduleTemplate.OneCCode`, `VacationType.OneCCode`;
  `Employee.TimesheetNumber` is the employee code. `Employee.OneCVacationLeft` holds `vacationLeft`.

### Pull rules

- **Organisations:** matched by `OneCCode`, then by tax ID against `OrganisationNumber`, then by name. Name and
  number are taken from 1C. Never deleted.
- **Employees:** matched by `TimesheetNumber`. An employee without a timesheet number whose personal ID matches
  is linked instead of creating a duplicate; a personal ID held by an employee with another timesheet number is
  reported and skipped. A new employee gets pay type `FixedSalary`. The kiosk code (`UniqueId`) is the
  shortest unused suffix of the numeric personal ID, starting at four digits. If none is available,
  the code stays blank and the sync reports the issue. HR can edit the code in Punch, and later syncs preserve it.
  Employees with a timesheet number that 1C did not send become inactive, except those listed in `problems`.
  Gender is not taken over.
- **Kiosk code:** the index on `UniqueId` is not unique, because LiteDB stores every empty code as null; a
  non-empty code is still rejected when another employee has it. No login is created for an employee without
  a kiosk code (the initial password is the kiosk code); it is created when HR sets one.
- **Schedule templates and absence types:** matched by code, then by name ignoring case and surrounding spaces
  (absence types then by `IntegrationValue` = code), otherwise created. A created absence type counts as used
  leave only when `reducesVacationBalance` is true. Never deleted.
- **Schedules:** each item becomes a one-day schedule. `ScheduleType` keeps the wording of the matched Punch
  template when it agrees on day/night, otherwise it is `Day` or `Night`; Punch recognises night schedules by
  the text and by `ShiftEnd < ShiftStart`.
- **Full replace (schedules, absences):** for employees synchronised in this run, records inside `from..to` that
  are identical to what 1C sends are kept, other records inside are deleted, records crossing the edge keep only
  their part outside the window, and the rest of what 1C sends is added. Vacation days of a cut record are
  recalculated with Punch's working days.
- **Holidays:** a new date reuses a matching earlier year's name when available; an existing one keeps its name and kiosk design and is made
  active; a holiday inside the range that 1C no longer lists is deleted.

### Push rules

- **Punches:** every punch of an employee with a timesheet number, dated on or after
  `startDate`, whose payload hash differs from the one stored in `oneCPunchSync`. `photo` is added when
  `loadPhotos` is on and 1C has not yet accepted the punch with a photo. Batches of 200, or 50 while photos are
  sent.
- **Adjustments:** the latest `HourAdjustment` per employee and day, for days after `lockDate` and from
  `startDate`; empty hours are sent as 0.
- **Deletion:** a stored state with an accepted payload whose punch (or adjustment) is gone, or no longer
  qualifies, is sent again from that payload with `deleted: true` (adjustments with 0 hours). An accepted deletion
  removes the state. Adjustment days that are closed or before the start date are left alone.
- **Schedule changes:** when 1C adds or changes a schedule, Punch resends punches for that employee and day
  using their original IDs. For overnight shifts, this includes next-day Out punches before the shift cutoff.
  Schedule-triggered resends stay pending until 1C accepts them.
- **Rejections:** unchanged punches without a pending schedule resend and permanently rejected adjustments stay suppressed. Adjustments rejected
  as `no_schedule`, `period_locked`, `write_failed` or `unknown_employee` are retried on the next run while
  their day is open, including deletions. Items 1C did not answer are also sent on the next run.

### Times

LiteDB stores every `DateTime` as a UTC instant and returns it in the server's local time; `Local` and
`Unspecified` values are taken as server-local on write. So whether a punch was stamped with `DateTime.Now`,
`DateTime.UtcNow` or a time the kiosk sent with an offset, it reads back as the same server-local time, and the
wall-clock values Punch builds itself (manual punches, auto punch-out at the shift end, schedules) are server-local
too. Punch's business time is therefore the server's local time, and `time`, `createdAt` and `updatedAt` are sent
as that wall clock. **The server must run in the Tbilisi time zone**; the «1C exchange» tab shows a warning when it
does not. Schedule times and dates from 1C are wall-clock values and are used as they are.

### While the exchange is on

Read-only (server-side refusal, buttons hidden):

- employees: create and delete; on edit, name, personal ID, timesheet number, birth date, phone, e-mail,
  organisation, position, employment dates and the active flag;
- schedules and schedule templates, including the grid, calendar edits and the punch-type impact step;
- holidays: create, copy, delete and the date and active flag; name, description and kiosk design stay editable;
- vacation types and vacations, including calendar actions;
- approving vacation requests (leave is entered in 1C; a request can still be rejected).

Punches, hour adjustments, variance review, kiosks, users, roles and organisations stay editable. The leave balance
shown on the dashboards and in the vacation balance report is `vacationLeft` for the current year when 1C has one.
