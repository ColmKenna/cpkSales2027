# Online-First Sibling Spec Amendments

**Purpose:** Global normalization rules and spec-by-spec cleanup across all 14 sibling documents so online live behavior is the default and offline sync lives exclusively in `offline-and-sync-addendum.md`.

## Global Normalization Rules
1. **Propagate changes live:** Replace `"at next Sync"`, `"after syncing"`, and `"via the Morning Snapshot"` with immediate live effect.
2. **Unify the rep surface:** Replace `"on the tablet"` / `"tablet vs. laptop"` splits with **"the Rep Website"**.
3. **Standardize lifecycle vocabulary:** `In Progress` → **`Draft`**, `Ready to Send` / `Synced` → **`Submitted` / `Pending`**, `Sent` (warehouse) / `"sent to customer"` → **`Despatched`**.
4. **Remove staleness hedging:** Strip `"as of [date] sync"` wording from online rep scenarios.
5. **Keep one shared seam:** Retain **`Valid when captured`** (`BR-NEW-006`) and **`Open orders go through`** everywhere.
6. **Point offline scenarios to the Addendum:** Move every offline-only scenario into `OS-001`–`OS-009`.

## Spec-by-Spec Summary
1. **`staff-and-tablet-sign-in.md` → `staff-sign-in.md`:** Retain `US-001`–`US-002`; move `US-003`–`US-005` to `OS-005`–`OS-007`.
2. **`product-management.md`:** Dated Base Prices switch automatically on server; product/permission changes apply live.
3. **`range-lifecycle.md`:** Live Availability, Run-out, and Replacements; no sync time hedging; negative `Remaining` routed to Head Office (`OS-009` AC-4 for offline oversell).
4. **`customer-directory.md`:** Live GPS capture (`US-005`), live temporary closure updates (`US-010`), permanent close guards Drafts while Pending continue (`US-011`).
5. **`coverage-management.md`:** Left Visits and Specialists appear live; Restriction Permission changes apply on next request (Drafts flagged, Pending unaffected).
6. **`pricing.md`:** Server-side Best Price Wins; FOC returns to monthly allowance immediately on unavailable-line removal; offline scenarios moved to `OS-009` AC-1.
7. **`promotions.md`:** Whole-day periods retained for trading-calendar hygiene & Phase 2 compatibility; live activation on server; offline scenarios moved to `OS-009` AC-1.
8. **`visit-planning.md`:** Live access for Cover; `US-014` (`Schedule Conflict`) moved to `OS-008`; manager edits appear live.
9. **`master-branch-ordering.md`:** Adaptive responsive Rep Website viewports (desktop grid / narrow-viewport product-at-a-time); `Split Review` creates `Draft` Orders; `Range Review` saves live as `Proposed`.
10. **`prospecting-and-leads.md`:** Live Lead/Prospect save; non-blocking server Duplicate Match check on save; `Draft`/`Pending` order states.
11. **`head-office-order-processing.md`:** Live order submission & despatch status; `"Sent"` vs. `"sent to customer"` clash isolated to `OS-004`.
12. **`self-service.md`:** Live-figures principle applies to both Self-Service and Rep Website; background-tablet-sync exception moved to `OS-009` AC-5.
13. **`targets-and-performance.md`:** `R-10 Rep Performance` available on connected Rep Website; offline tablet mode remains without performance views.
14. **`stock-allocation.md`:** Offline snapshot spike moved to Phase 2 prerequisite; `"Accepted, partly sent"` aligned to `"Accepted, partly despatched"`.