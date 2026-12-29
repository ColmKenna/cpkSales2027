# 05 · Head Office Order Processing (Online-First Core)

**Bounded context:** Ordering — Head Office Side  
**Target releases:** MVP (`HO-008A`, `HO-004`), Iter 2 (`HO-008B`), Iter 9 (`HO-005`), Iter 10 (`HO-005b`), Iter 11 (`HO-002A`, `HO-006`, `HO-007`, `HO-008C`), Iter 12 (`HO-002B`), Iter 13 (`HO-006b`)  
**Surfaces:** Head Office Website (`H-01`–`H-06`, `H-31`); Manager Website (`M-17`)  
**Superseded legacy stories:** `HO-001` (Bulk Accept) and `HO-003` (Decide Flagged Order) are replaced by `HO-008`, `HO-006`, and `SA-003`/`SA-004` per `BR-NEW-001`.

---

## 1. Ubiquitous Language & Design Decisions
* **Automatic cut-off pipeline (`BR-NEW-001` / `BR-NEW-009`):** Routine orders are never manually accepted. Submitted orders sit in `Pending` until the daily order cut-off, when they accept automatically and release to the warehouse.
* **Read-only order lines:** Head Office never edits order lines or quantities directly; shortages are handled via Stock Allocation Partial Releases (`SA-004`) and credit/exception stops via pre-cut-off `Hold` / `Reject` (`H2.9` / `WI-070`).
* **Clean online status vocabulary:** Online surfaces use `Draft`, `Pending`, `Held`, `Accepted`, `Accepted, partly despatched`, `Rejected`, and `Cancelled`.

---

## 2. User Stories

### HO-008: Orders within policy go through automatically at cut-off *(MVP: HO-008A / Iter 2: HO-008B / Iter 11: HO-008C · Must Have)*
```gherkin
Scenario 1: Automatic acceptance at cut-off (HO-008A)
Given an order is Pending when the daily order cut-off passes
Then it transitions automatically to Accepted and releases to the warehouse
And Order Detail (H-02) shows no manual Accept or override/FOC approval controls

Scenario 2: Auto-remove Unavailable lines (HO-008B)
Given a Pending Order contains a line (ordinary or FOC) whose product is now Unavailable
When cut-off runs
Then that line is removed automatically, the remaining lines accept normally, and the rep receives a live "not supplied" alert on R-01 Home

Scenario 3: Shortfall routing & Prospect conversion (HO-008C)
Given a Pending Order has Stock Shortfall/Oversold lines or is a Prospect's first Order
When cut-off runs
Then short quantities route to Stock Allocation as Outstanding, and an Accepted Prospect Order converts the Prospect to a Customer live
```

### HO-004: Record despatches from the warehouse report *(MVP · Must Have)*
```gherkin
Scenario 1: Everything shipped
Given an Accepted Order with 6 lines all Outstanding
When I open Record Despatch (H-03)
Then every line pre-fills at its Outstanding quantity with today's date
And on confirm the Order is Accepted (all despatched)

Scenario 2: Partial despatch & live visibility
When I change SPF30 from 36 to 24 and confirm
Then the line shows "24 despatched 12 Oct · 12 outstanding", the Order is Accepted, partly despatched, and the rep and customer see this live immediately

Scenario 3: Reject over-despatch
When I enter 40 for a line with 36 outstanding
Then it is rejected with "Only 36 outstanding"
```

### HO-002: See why an order is flagged *(Iter 11: HO-002A / Iter 12: HO-002B · Must Have)*
```gherkin
Scenario 1: Operational read-only annotations (HO-002A)
When I open Order Detail (H-02)
Then any applicable plain-sentence annotations appear (Watched Product with note, Rep-flagged, New Location, Unavailable Line, Oversold, Prospect Conversion, Stock Shortfall)

Scenario 2: Large order annotation (HO-002B)
Given TP-007 supplies a Large Baseline
When an order exceeds the threshold
Then H-02 displays the plain-sentence Large annotation (e.g. "3.2× expected pace for October")
```

### HO-005: Decide a Range Proposal *(Iter 9 · Must Have)*
```gherkin
Scenario 1: Persistent Worklist label & per-Range decision
When a rep submits a Range Review proposal
Then it appears persistently labelled at the top of H-01 Worklist and Head Office confirms or rejects per whole Range (with a reason per rejected Range)
```

### HO-005b: Decide a Duplicate Match *(Iter 10 · Must Have)*
```gherkin
Scenario 1: Side-by-side Duplicate Review
When a Prospect matches an existing Location on save
Then it appears above orders on H-01 showing both records side by side and the existing Location's ordering pattern
```

### HO-006: Work Held Orders & Hold/Reject Pending *(Iter 11 · Must Have)*
```gherkin
Scenario 1: Manual Hold before cut-off
When I Hold a Pending Order on H-02 with internal note "Credit limit query"
Then the order does not auto-accept at cut-off, cannot be edited by rep or customer, and shows them "On hold — we'll be in touch" (hiding the internal note)

Scenario 2: Release or Reject from Held Orders (H-06)
When I open Held Orders (oldest hold first) and click Release
Then the order accepts immediately and releases to the warehouse
When I click Reject with a reason
Then the order is Rejected and the reason is shown to the rep and customer
```

### HO-006b: Approve a Customer User account (`M-17`) *(Iter 13 · Must Have)*
```gherkin
Scenario 1: Manager approval / decline
When a rep creates a Customer User account
Then it appears on the Sales Manager's M-17 queue (with email link) to Approve (sending invite) or Decline (requiring a reason shown on the rep's R-01 Home)
```

### HO-007: Mark a Watched Product *(Iter 11 · Should Have)*
```gherkin
Scenario 1: Toggle Watched flag
When I mark a product as Watched with note "Controlled batch"
Then orders containing it carry that annotation on H-02 until unmarked
```