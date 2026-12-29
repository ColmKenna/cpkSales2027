# 11 · Prospecting & Leads (Online-First Core)

**Bounded context:** Prospecting, at the edge of Sales Operations and Customer Directory  
**Target release:** Iteration 10 (`PL-001`–`PL-007`, `HO-005b`, `A1-018`, `A1-019`)  
**Primary users:** Field Salesperson (lead capture, cold-call prospect drafts, first orders); Head Office User (Duplicate Match review)  
**Surfaces:** Rep Website (`R-11`, `R-12`, `R-04`, `R-05`); Head Office Website (`H-01`, `H-05`)  
**Phase 2 Offline Reference:** Offline car-park capture and Sync-triggered Duplicate Match are extracted to `offline-and-sync-addendum.md` (`OS-009` AC-3).

---

## 1. Ubiquitous Language & Design Decisions

* **Lead:** An unvisited opportunity tip (not a Location). States: `Active`, `Scheduled` (dormant until `Actionable From` date), `Stale` (no activity past Stale Period), `Converted` (visited → became a Prospect), `Dead` (closed with reason).
* **Prospect:** A visited non-customer Location. Saved as an in-shop draft with a `"To complete"` missing-fields checklist; carries `Susceptibility` (`High`, `Medium`, `Low` + notes) and `What they sell` (reusing the Competitor Note shape). Converts to a Customer automatically on its first Accepted Order (`HO-008C`).
* **Cold-calling is never blocked (Non-blocking Duplicate Match on save):** Because reps cannot see other reps' Locations, saving a new Prospect immediately triggers a server-side Duplicate Match check (by name, address, and Town) without blocking the rep. Likely matches queue to Head Office Duplicate Review (`H-05`), and the rep sees the decided outcome live.
* **Stale Customer (human judgement):** Never a system status. On `H-05`, Head Office sees the existing Location's ordering pattern (`"Last order 14 Mar 2026 · previously ordered roughly every 5 weeks"`) to judge whether to hand over a lapsed account.

---

## 2. User Stories

### PL-001: Capture a lead quickly *(Iter 10 · Must Have)*
```gherkin
Scenario 1: Minimal quick capture (R-11)
When I enter "New chemist, Main Street Arklow", source "Mentioned by Murphy's Rathdrum", and optional Actionable From date
Then the Lead saves live immediately as Active (or Scheduled if Actionable From is in the future) assigned to me
```

### PL-002: Work my leads *(Iter 10 · Must Have)*
```gherkin
Scenario 1: Active, Stale, Scheduled, and Dead
When I open My Leads (R-11)
Then Active and Stale leads ("No activity for 9 weeks — follow up or archive") appear by default, while Scheduled and Dead leads sit behind filters
And closing a Lead with reason "Unit never opened" marks it Dead and removes it from the active list
```

### PL-003: Convert a lead by visiting it *(Iter 10 · Must Have)*
```gherkin
Scenario 1: Visit pre-fills Prospect
When I tap Visit on an Active Lead
Then a new Prospect opens pre-filled with the Lead's details and saving the Prospect marks the Lead Converted
```

### PL-004: Create a prospect in the shop *(Iter 10 · Must Have)*
```gherkin
Scenario 1: In-shop Prospect draft (R-12)
When I enter name, Town, Susceptibility "High", "What they sell" (using Competitor Note shape), notes, and optional GPS
Then the Prospect saves live as a draft listing "To complete: address, contact details, location type"
And a non-blocking Duplicate Match check runs on the server immediately
```

### PL-005: Complete a prospect after the visit *(Iter 10 · Should Have)*
```gherkin
Scenario 1: Finish missing fields later
When I open my incomplete Prospect from the to-finish list and fill in address, Main Contact, and Location Type
Then the "To complete" checklist clears while preserving Susceptibility history
```

### PL-006: Decide a duplicate *(Iter 10 · Must Have)*
```gherkin
Scenario 1: Four Head Office outcomes on H-05
Given a Prospect matches an existing Location on save
When Head Office opens Duplicate Review (H-05) showing both records side by side and the existing Location's ordering pattern
Then Head Office can choose:
  1. Keep with current rep (discard duplicate; rep sees "Already covered by [rep]")
  2. Hand over lapsed account (reassign Location to proposing rep; rep sees "Already a customer — now assigned to you, last ordered 14 Mar 2026")
  3. Merge two prospects (keeps one Prospect with both reps' notes)
  4. Dismiss as new (clears flag; Prospect continues normally)
```

### PL-007: Order against a prospect and convert it *(Iter 10 · Must Have)*
```gherkin
Scenario 1: First Accepted Order converts Prospect -> Customer
When I record a Call and submit a Draft -> Pending Order at a Prospect
Then the Order carries the annotation "Prospect — accepting converts to customer"
And when it accepts at cut-off (HO-008C), the Prospect converts to a Customer live; if Rejected, it remains a Prospect with the reason shown
```