# 09 · Visit Planning (Online-First Core)

**Bounded context:** Visit Planning, within Sales Operations  
**Target releases:** Iteration 7 (`VP-001`–`VP-009`) & Iteration 8 (`VP-010`–`VP-013`, `VP-015`, `VP-016`)  
**Primary users:** Sales Manager (cadence, absences, cover, campaigns, one-offs, overview); Field Salesperson (weekly planner, Cycle End Digest, campaign outcomes)  
**Surfaces:** Rep Website (`R-01`, `R-04`, `R-07`, `R-08`, `R-09`); Manager Website (`M-01`–`M-04`, `M-16`)  
**Phase 2 Offline Reference:** Offline-vs-manager Schedule Conflicts (`US-014`, `M-05`) are extracted to `offline-and-sync-addendum.md` (`OS-008`).

---

## 1. Ubiquitous Language & Design Decisions

* **Visit Due:** A Location a rep is expected to visit within a **Due Window**, completed by a qualifying Call within that window:
  * **Recurring Visit Due:** Generated automatically on a fixed calendar from the Location's **Visit Frequency** and **Cycle Start**, one per **Cycle Period**.
  * **One-off Visit Due:** Created by a manager for a specific reason—either alone (`M-16`, starting from the Location; defaults to Primary Rep or routes to any rep for this visit only without changing Location assignment) or as part of a **Visit Campaign**.
* **Due Reason & Due Reason Type:** Optional manager note explaining why a deadline matters (`"Autumn range order deadline"`), paired with a structured **Due Reason Type** (icon + colour from a controlled set, never colour alone). Shown everywhere and strengthens past-due warnings.
* **Suggested Day vs. Scheduled Day:** `Suggested Day` is the manager's recommendation shown *beside* the picker, never auto-applied. `Scheduled Day` is chosen and owned by the rep.
* **Visit Duration, Travel Allowance & Day Load:** Duration defaults from Location Profiles (longest wins across multiple profiles) and is overridable per Location, per One-off Visit Due, or when scheduling. Day Load = scheduled durations + flat Travel Allowance per visit vs. Working Day (reduced by partial Planned Absence). Exceeding Working Day shows `"Over by X"` and never blocks.
* **Planned Absence & Absence Decision:** Days a rep is off; commits immediately to block the calendar and return scheduled visits to Unscheduled. Manager decides affected visits (`Extend`, `Keep`, or `Cover` + Apply-to-all); undecided absences show `"Needs a decision"` while windows remain unchanged.
* **Cover (Live Access):** Temporarily assigns a Visit Due to a **Covering Rep** for its Due Window without changing Location ownership. The covering rep immediately gains live access to the Location, its Suggested List, and recent Calls/Orders for the window. Any rep may cover; their manager receives a non-blocking `"Covering for another team"` notice.
* **Overdue, Missed & Cycle End Digest:** A Visit Due whose window ends without a Call becomes **Overdue**. Only a person marks it **Missed** (optional reason), prompted by the Sunday **Cycle End Digest** (`R-09`).
* **One Call clears all (with One-off exception):** Any qualifying Call completes every open Recurring Visit Due at that Location (Overdue and current period). Campaign Visit Dues require a `Completes visit: yes` Campaign Outcome. **Exception (`VP015-F/F2`):** a Call made for a single One-off Visit Due completes *only* that one-off and leaves any open Recurring Visit Due open.

---

## 2. User Stories

### VP-001: Override Visit Frequency & Duration on a Location *(Iter 7 · Must Have)*
```gherkin
Scenario 1: Per-Location cadence override
Given Murphy's Rathdrum inherits "Every 4 weeks · 30 mins" from its Location Profile
When I override it to "Every 2 weeks · 45 mins" with Cycle Start 5 Oct
Then the Location generates Recurring Visit Dues every 2 weeks at 45 mins regardless of profile changes
```

### VP-002: Generate Recurring Visit Dues per Cycle Period *(Iter 7 · Must Have)*
```gherkin
Scenario 1: Fixed-calendar generation
Given Murphy's Rathdrum has frequency "Every 4 weeks" from 5 Oct
Then Recurring Visit Dues generate across the Generation Horizon on fixed 4-week windows (never drifting when a visit happens early or late)
```

### VP-003: View my planner (calendar + Town list / map) *(Iter 7 · Must Have)*
```gherkin
Scenario 1: Calendar beside Town list and Map (R-08)
When I open Planner (R-08)
Then I see the weekly calendar beside an unscheduled panel toggling between a Town-grouped list (sorted by deadline) and a Map (pins coloured by day AND marked with a day letter; un-geocoded shops listed below)
And selecting a Location highlights it across both views
```

### VP-004: Schedule visits onto days *(Iter 7 · Must Have)*
```gherkin
Scenario 1: Drag-and-drop and keyboard scheduling
When I drag a visit onto Tuesday OR select it and choose "Schedule on… Tuesday"
Then it schedules live on Tuesday and updates my Day Load

Scenario 2: Absence block & past-due warning
When I attempt to schedule onto a Planned Absence day
Then it is blocked
When I schedule onto a day after the Due Window
Then a warning shows the due date (and Due Reason if present) while still allowing confirmation
```

### VP-005: See day load and over-limit warnings *(Iter 7 · Should Have)*
```gherkin
Scenario 1: Soft over-limit warning
Given my Working Day is 8h and Tuesday's visits + Travel Allowance total 8h 20m
Then Tuesday displays "8h 20m of 8h · Over by 20m" without blocking further scheduling
```

### VP-006: Record a Planned Absence *(Iter 7 · Must Have)*
```gherkin
Scenario 1: Immediate calendar block & overlap extension
When I record a Planned Absence for Colm on 12–14 Oct on M-02
Then it commits immediately, blocks those days on Colm's Planner, and returns any visits scheduled on those days to Unscheduled
And if an absence already overlaps, the UI offers "Extend existing"
```

### VP-007: Decide how an absence affects visits *(Iter 7 · Must Have)*
```gherkin
Scenario 1: Per-visit decisions & Apply-to-all
Given 6 visits fall inside Colm's Planned Absence
When I open M-02 Absence Decisions
Then I can choose Extend, Keep, or Cover per visit (or Apply-to-all), and any undecided absence stays flagged "Needs a decision"
```

### VP-008: Cover a visit with another rep *(Iter 7 · Must Have)*
```gherkin
Scenario 1: Live temporary access
When I assign Aoife to cover Murphy's Rathdrum for Colm during 12–16 Oct
Then Murphy's appears live on Aoife's Home (R-01) with "Covering for Colm", granting live access to its Suggested List and recent Calls/Orders for that window without changing Primary Rep
```

### VP-009: Action the weekly Cycle End Digest *(Iter 7 · Must Have)*
```gherkin
Scenario 1: Keep Overdue vs Mark Missed (R-09)
Given 4 visits reached cycle end without a Call
When Colm opens the Sunday Cycle End Digest (R-09)
Then he can choose Keep Overdue or Mark Missed (with optional row reason) or Apply-to-all; unactioned items reappear next week under "Still open"
```

### VP-010: Manager overview by rep or region *(Iter 8 · Must Have)*
```gherkin
Scenario 1: Exception-driven overview (M-01)
When Fiona opens Visit Planning Overview (M-01)
Then it defaults to By rep (remembering her last pivot between By rep and By region)
And displays Overdue, Missed, absence decisions, due <14d, Over days, handover pending, a standing "N Locations unassigned" header, and any "Covering for another team" line
```

### VP-011: Create a Visit Campaign *(Iter 8 · Must Have)*
```gherkin
Scenario 1: Filter -> Review -> Create with Specialist routing (M-03)
When Fiona filters Locations for "Autumn range launch", reviews matches (routed automatically to matching Specialists, prompting explicitly if multiple Specialists match, or offering inline permanent assign for unassigned Locations), sets Due Window, Due Reason, and Outcome List, and confirms
Then One-off Visit Dues are created live across the selected reps
```

### VP-012: Track and change a campaign *(Iter 8 · Must Have)*
```gherkin
Scenario 1: Progress, extend all, and cancel (M-04)
When Fiona opens Campaign Detail (M-04)
Then she sees progress ("22 of 38 done"), outcome breakdown, by-rep drill-down, and can extend all deadlines or cancel individual visits live
```

### VP-013: Record a Campaign Outcome on a Call *(Iter 8 · Must Have)*
```gherkin
Scenario 1: Completing vs non-completing outcome
Given Murphy's Pharmacy has open campaign "Autumn range launch"
When Colm records a Call on R-04 and chooses outcome "Pitched — declined" (Completes visit: yes)
Then both the campaign Visit Due and any open Recurring Visit Due complete
When he chooses a non-completing outcome (Completes visit: no)
Then the campaign Visit Due remains open
```

### VP-015: Add a single One-off Visit Due with a reason *(Iter 8 · Should Have)*
```gherkin
Scenario 1: Single one-off & independent completion (M-16)
When Fiona adds a One-off Visit Due from Murphy's Location page (Primary Rep preselected, nearby-visit notice shown)
Then it appears live on the rep's Planner and Home
And completing it with a Call completes only that One-off Visit Due, leaving any open Recurring Visit Due open
```

### VP-016: Maintain Visit Due Reason Types *(Iter 8 · Should Have)*
```gherkin
Scenario 1: Controlled reason types
When an authorised manager maintains Visit Due Reason Types
Then each type has a name, icon, and colour from a controlled set (never colour alone) and uses archive-not-delete
```