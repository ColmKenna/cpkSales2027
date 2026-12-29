# Area 1: Rep at a Location (Online-First Core Specification)

**Status:** Refactored for Online-First Core (incorporating all UX amendments through 26 September 2026)  
**Bounded context:** Sales Operations (field visit), with Ordering at its edge  
**Primary user:** Field Salesperson  
**Surface:** Responsive **Rep Website** (desktop, laptop, tablet browser, and mobile browser). Offline caching, local queues, and Sync are extracted into the standalone *Offline & Sync Addendum* so the core product operates on live data with zero sync vocabulary.  
**Core screens:** Home (Today & Exceptions), Week Agenda (quick moves; full planning in Area 9), Location Search, Location Hub (including Master Location view), Call & Stock Check, Order Entry (Order Pad, Low Tab, Search All, Review), and Order / Call Detail.

---

## 1. Bounded Context & Scope

### Bounded Context
* **Domain area:** Sales Operations — executing visits and phone calls, checking stock, noting competitors, prospecting, and capturing Orders. Orders are drafted here and enter the Ordering pipeline immediately upon submission.
* **Cross-cutting architectural seam (for future offline support):** Every submitted Call, Stock Check, and Order is written through an idempotent domain command and evaluated under **"Valid when captured"** — once submitted, a later availability change, run-out exhaustion, reassignment, or permission removal never blocks processing of an already-captured item. Online, capture time and submit time are the same instant; a future offline tablet client will submit against the exact same API with its capture timestamp.

### Ubiquitous Language
* **Call** — A recorded contact between a Field Salesperson and a Location. Carries a **Call Channel** (*In person* or *Phone*) and one or more **Call Purposes** (*Pitch* with notes, *Stock Check* / *Stock mentioned*, or *Range Review* at a Master Location). May carry Competitor Notes, Campaign Outcomes, and an attached Order.
* **Correction** — Editing an existing value in a saved Call (Channel, Pitch notes, counts, Low marks, Competitor Note text) or removing a line/note. Performed directly in place; adding new activity uses a **Follow-up Call**.
* **Follow-up Call** — A new Call linked to an earlier Call at the same Location, recording anything *added* after the original was saved (a forgotten pitch, an unchecked product, or a new Competitor Note).
* **Competitor Note** — Free-text note on a Call about competitor products seen at a Location. Each note has one **link type**: *None*, *Products* (one or more), *Range* (one), or *Category* (one).
* **Stock Check** — Per-product counts captured during an in-person Call, starting from a **Suggested List** (lines from the Location's last Stock Check—counted or *Not checked*—merged with products from its last 3 Accepted Orders). On a *Phone* Call, this section adapts to **Stock mentioned**.
* **Not checked** — A Suggested List line saved without a count; preserved on the next visit's Suggested List.
* **Low / Low Stock Hint** — **Low** is always the rep's judgement ("reorder this"). When a count is at or below the Location's resolved **Low Stock Threshold** (highest threshold wins across multiple Location Profiles), the UI shows `"Below low-stock level (N)"` beneath the Low tick without ever pre-ticking it.
* **Low tab** — A catch-up tab inside Order Entry listing every Low item from this Call (or carried forward from the Location's most recent Call when ordering without a Call) with one explicit state: `not added`, `ADDED (qty)`, `REMOVED`, `REPLACED (product, qty)`, or `CAN'T ADD (reason)`.
* **Order** — A request for products and quantities for a Location, dated the day it was taken. Core states:
  * **Draft** — Being built by the rep; editable or deletable; not yet visible to fulfilment.
  * **Pending** — Submitted by the rep and awaiting the next order cut-off. Editable or cancellable in place by the Capturing Rep until cut-off.
  * **Accepted** — Automatically accepted at the order cut-off and passed to fulfilment. Read-only. (May show *Accepted, partly despatched* as warehouse despatches are recorded.)
  * **Rejected / Cancelled** — Closed without fulfilment, with a reason shown.
* **Order Pad** — The opening view of Order Entry: the rep's assigned Ranges plus unranged products (and, at a chain branch, each confirmed Agreed Range as a stacked section above the pad). Search reaches all non-Restricted products.
* **Sellability & Availability State (Live)** — Range assignment is a guide, not a limit; `Outside your ranges` is a neutral label. Availability is always live:
  * **Active** — Orderable normally.
  * **Discontinuing** — Orderable; flagged `"Discontinuing"` with direct Replacements.
  * **Run-out** — Orderable; flagged `"Limited stock, no restock — not guaranteed until confirmed by head office. About N left"`, with direct Replacements. Remaining is live but remains an estimate, not a guarantee.
  * **Temporarily Unavailable** — Not orderable; countable in Stock Checks. Shows `"Back in stock around [date]"` when an Expected Back date is set.
  * **Unavailable** — Not orderable; countable in Stock Checks. Shows reason (`"no longer in an active range"` or `"retired"`) and direct Replacements.
* **Not supplied** — A line removed automatically during processing because stock became unavailable. Counted on Home until the rep marks `"Told them"` or logs a subsequent Call at that Location.
* **Unit of Measure** — *Each* (whole numbers $\ge 1$) or a measure (kg, litre, metre) with a **Minimum** and **Quantity Step**.
* **Resolved Price (Live)** — Calculated server-side using **Best Price Wins** across Base Price, every **Price Tier** the Customer holds, **Quantity Breaks**, and live **Promotions**. Shows winner, source, runner-up tier price, and full candidate list on demand.
* **Break Prompt / Offer Summary** — Live line-level prompt showing money saved by reaching the next break, and order-level summary of applied offers, offers within reach, and offers lost due to edits.
* **Price Override & Free of Charge (FOC)** — A rep-entered lower price (with reason) within their discount allowance, or a €0.00 FOC line on a **Discontinuing** product within their monthly FOC allowance. Applied immediately at capture without head-office approval.
* **Capturing Rep** — The rep who took the Order (distinct from the Location's Primary Rep where attributed performance counts).
* **Restricted Product** — A product in a Restriction Group; completely hidden from reps without the matching Restriction Permission across every screen and search.
* **Replacement** — An ordinary product linked as a successor; displayed only from *Discontinuing* onward.
* **Visit Due / Visit Campaign / Campaign Outcome** — Manager-requested visits within a Due Window (with optional Due Reason and Suggested Day), bulk campaigns with Outcome Lists (`Completes visit: yes/no`), plus **Cover** (temporary visit for another rep) and **Left Visit** (`"Handover — finish visit"`).
* **Lead / Prospect** — A **Lead** is an unvisited opportunity note; visiting it creates a **Prospect** Location (saved as a draft, completed later, converted to Customer on first Accepted Order).
* **Visit sequence** — Driving order of stops for a day (grouped by Town by default; never called "order").

---

## 2. User Stories

### US-001: See today as a record, what's at risk, and active exceptions
* **Legacy ID:** Area 1 US-003 | **Priority:** Must Have | **Status:** Ready
* **Story:** As a Field Salesperson, I want Home to show today's visits, what I've completed, Overdue and Due soon items, and live exceptions so that I know where I'm going, what I've done, and what needs action.
* **Acceptance Criteria:**
  1. Today's Scheduled Visits appear grouped by Town with Due Reason, Cover badge, or Left Visit marker.
  2. Completed visits show as `Done` with any Call and Order (and live state: `Draft`, `Pending`, `Accepted`) beneath. Unplanned Calls and phone Orders appear chronologically under Today.
  3. Overdue and Due soon (within 14 days) stay visible even when nothing is scheduled today.
  4. If cycle decisions are waiting in the weekly Cycle End Digest, Home shows the live count linking straight to the digest.
  5. `"not supplied"` order count opens affected orders showing Location, removed lines, and reason.
  6. `"Told them"` marks all unacknowledged removed lines as told with a timestamp, greys the row with `"Undo"`, and decrements the count. Logging any Call at that Location also clears its unacknowledged lines.
  7. Collapsed `"Customer requests"` section shows expired self-service invite re-requests (`"Send new invitation"`) and manager account declines. Hidden when empty.

### US-002: Find and open any assigned Location
* **Legacy ID:** Area 1 US-004 | **Priority:** Must Have | **Status:** Ready
* **Story:** As a Field Salesperson, I want to search all my assigned Locations and open a Location hub so that I can record an unplanned Call, take a phone Order, or review shop details immediately.
* **Acceptance Criteria:**
  1. Live search returns matching assigned Locations within 1 second across 500+ Locations (Location name dominant, Town secondary).
  2. No match shows `"No assigned locations match '[query]'"` noting only assigned Locations are searchable.
  3. Location hub shows address, Main Contact with live status, open Visit Due, temporary closure status, GPS precision with `"Set location from GPS"` (confirms if $>2\text{ km}$), recent Calls/Orders, and `Record Call` / `New Order`.
  4. Selecting a Contact shows `"Set up online ordering"` or current self-service account status.
  5. Permanently Closed Locations are searchable and read-only. Reassigned Locations show `"No longer assigned to you"` and withdraw new Call/Order actions while leaving submitted orders visible.

### US-003: Move a visit on the week agenda
* **Legacy ID:** Area 1 US-005 | **Priority:** Should Have | **Status:** Ready
* **Story:** As a Field Salesperson, I want to move a visit to another day directly from my agenda—with a prompt for other visits in the same Town—so that I can reshuffle my route quickly when plans change.
* **Acceptance Criteria:**
  1. `"Move to…"` displays the day picker beside manager `Suggested Day` and `Due Reason`, saving immediately.
  2. Same-Town prompt offers to move other visits in the same Town scheduled on the original day.
  3. Past due date warning (with or without Due Reason) allows confirming or picking another day.
  4. Moved visit joins the end of its Town group in the target day's visit sequence.

### US-004: Set today's visit sequence
* **Legacy ID:** Area 1 US-020 | **Priority:** Could Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Today's visits default to grouping by Town.
  2. Dragging or `Move up` / `Move down` persists the custom sequence live for the day.
  3. Visits moved into today later append to the end of their Town group.

### US-005: Record a Call
* **Legacy ID:** Area 1 US-006 | **Priority:** Must Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Channel required (`In person` or `Phone`), neither pre-selected.
  2. Content required (Pitch notes, Stock Check/Stock mentioned, Competitor Notes, or Campaign Outcome).
  3. In-person Call shows save review summary before persisting live and marking qualifying open Visit Due as `Done`.
  4. Phone Call switches stock section to `"Stock mentioned"` (`Low`, `Out` = Low + 0, `Add to order`, `"Add count"`, filter + catalogue search).
  5. Open Visit Campaigns display Campaign name, Due Reason, and Outcome List (one outcome per campaign per Call).

### US-006: Stock Check from a Suggested List
* **Legacy ID:** Area 1 US-007 | **Priority:** Must Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Merges last Stock Check (counted and `Not checked`) with last 3 Accepted Orders, deduplicated and labelled by source.
  2. Unavailable, Temporarily Unavailable, and `"Outside your ranges"` products remain countable; Restricted products never appear.
  3. Reps can remove rows or add any non-Restricted product via search/browse.
  4. Uncounted lines save as `Not checked` and persist to the next visit's Suggested List.
  5. Negative counts rejected with `"Enter 0 or more"`; empty history shows search/browse prompt.

### US-007: Mark a line Low and add it to the Order
* **Legacy ID:** Area 1 US-008 | **Priority:** Must Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Ticking `Low` and tapping `Add to order` opens an **empty** quantity popover showing name, recorded count, and live resolved price with source.
  2. Live Break Prompt updates as rep types; *Each* requires $\ge 1$, measure-based validates minimum & step.
  3. Creates or appends single Draft Order linked to Call; closes popover immediately.
  4. Lines already on Draft show `"On order (N)"`; unticking `Low` leaves Order line intact.
  5. Same popover opens from Order Entry's Low tab.

### US-008: See a Low Stock Hint
* **Legacy ID:** Area 1 US-009 | **Priority:** Could Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Count $\le$ resolved threshold (highest wins across multiple Location Profiles) shows `"Below low-stock level (N)"` beneath `Low`.
  2. Never pre-ticked.
  3. No hint when no threshold applies.

### US-009: See live availability states and count unavailable stock
* **Legacy ID:** Area 1 US-010 | **Priority:** Should Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Unavailable (`no longer in an active range` / `retired`) shows text + icon + Replacements; countable, not orderable.
  2. Temporarily Unavailable shows `"Back in stock around [date]"` when set; countable, not orderable.
  3. Discontinuing orderable with `"Discontinuing — replaced by [Replacement]"`.
  4. Run-out orderable with full non-truncated message: `"Limited stock, no restock — not guaranteed until confirmed by head office. About N left"`.
  5. Products made Unavailable while in Draft show `"Unavailable since you added it"` with Replacements.
  6. Always communicated via text + icon, never colour alone.

### US-010: See and order Replacements
* **Legacy ID:** Area 1 US-011 | **Priority:** Should Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Single replacement shown inline; multiple expand inline. Active products never show Replacements.
  2. Replacement picker on Unavailable Low line adds selected Replacements and marks original `REPLACED`.
  3. Outside-range Replacements selectable; chained unavailable Replacements unselectable with link to their own Replacements; Restricted hidden.

### US-011: Build and submit an Order
* **Legacy ID:** Area 1 US-012 | **Priority:** Must Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Order Pad (assigned Ranges + unranged + chain Agreed Range sections) + Search All (<1s) with `"Outside your ranges"` neutral tag.
  2. Low tab with explicit states (`not added`, `ADDED`, `REMOVED`, `REPLACED`, `CAN'T ADD`), no bulk add, carry-forward on standalone orders.
  3. Live Best Price Wins breakdown, Break Prompts, and Offer Summary (applied/within-reach/lost).
  4. Allowance-bounded Price Overrides (with floor shown) and Discontinuing FOC lines apply immediately without approval.
  5. Review order annotates high quantities (`"Usually about [N] here"`) without blocking; Submit moves `Draft → Pending` freezing prices/offers/UoM.

### US-012: Edit, cancel, or delete a Draft or Pending Order
* **Legacy ID:** Area 1 US-013 + R-04 Pending edit rule (`BR-NEW-009`) | **Priority:** Must Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Draft Orders can be edited or deleted (removing last line prompts to delete).
  2. Own `Pending` Orders can be edited or cancelled in place until daily cut-off.
  3. Customer-placed and other reps' Pending Orders are read-only.
  4. `Accepted`, `Rejected`, and `Cancelled` Orders are locked.

### US-013: Check a submitted Call or Order
* **Legacy ID:** Area 1 US-014 | **Priority:** Must Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Live status (`Pending`, `Accepted`, `Accepted, partly despatched`, `Rejected` with reason, `Cancelled`).
  2. Despatch progress and `"Not supplied"` removed line details with `"Told them"` / `"Undo"`.
  3. Applied rep overrides and FOC lines displayed as order facts.
  4. Saved Call view offers direct `Edit Call` and `Record follow-up call`.

### US-014: Correct a saved Call
* **Legacy ID:** Area 1 US-015 + R-04 Call correction rule | **Priority:** Should Have | **Status:** Ready
* **Acceptance Criteria:**
  1. `Edit Call` edits values and removes mistakenly entered lines/notes.
  2. No Add controls (`"Record a follow-up call"` offered instead).
  3. Saved Call cannot be deleted; preserves Visit Due completion.

### US-015: Record a Follow-up Call
* **Legacy ID:** Area 1 US-016 | **Priority:** Should Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Linked to original Call with own date, timestamp, and Channel.
  2. Latest count becomes current reading while history is retained.
  3. Completes open Visit Due in window if not yet completed.

### US-016: Add Competitor Notes to a Call
* **Legacy ID:** Area 1 US-018 | **Priority:** Should Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Multiple notes per Call; one link type each (`None`, `Products`, `Range`, `Category`); warns before clearing on switch.
  2. `Products` picker lists Call-counted products first, then search; Restricted hidden.
  3. Archived Ranges not offered for new notes but remain labelled on history.

### US-017: Hide Restricted Products without permission
* **Legacy ID:** Area 1 US-019 | **Priority:** Must Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Completely absent from Order Pad, search, Stock Check, Replacement & Competitor Note pickers.
  2. Immediate live enforcement on next request.
  3. Draft lines marked `"No longer available to you"`; submitted Pending/Accepted retained under *valid when captured*.

### US-018: Capture and work leads
* **Legacy ID:** Area 1 US-021 | **Priority:** Must Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Minimal quick capture saves immediately as `Active` or `Scheduled` Lead.
  2. `My Leads` shows `Active`/`Stale`; visiting converts to Prospect; closing with reason marks `Dead`.

### US-019: Create and complete a prospect
* **Legacy ID:** Area 1 US-022 | **Priority:** Must Have | **Status:** Ready
* **Acceptance Criteria:**
  1. In-shop draft saves live with missing-fields checklist.
  2. Non-blocking server Duplicate Match check on save queues likely matches to Head Office.
  3. First Accepted Order converts Prospect → Customer live.

### US-020: Work at a Master Location
* **Legacy ID:** Area 1 US-023 | **Priority:** Must Have | **Status:** Ready
* **Acceptance Criteria:**
  1. Master hub shows branches, confirmed Agreed Ranges, open proposals; `"Start multi-branch order"` is primary action.
  2. `Range Review` Call Purpose proposes whole catalogue Ranges to assign/remove, routed to top of Head Office Worklist.
  3. Adaptive Multi-Branch Order (desktop grid / mobile product-at-a-time) finishes on `Split Review`, creating one `Draft` Order per branch.
  4. Branch Order Pad shows stacked collapsible Agreed Range sections above normal pad (oldest/everyday first, deduplicated).