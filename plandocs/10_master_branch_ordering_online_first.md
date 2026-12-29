# 10 · Master & Branch Ordering (Online-First Core)

**Bounded context:** Ordering, extended for Master–Branch relationships  
**Target release:** Iteration 9 (`MB-001`–`MB-008`, `HO-005`, `A1-020`)  
**Primary users:** Field Salesperson (chain head offices & branches); Head Office User (Range Proposal decisions)  
**Surfaces:** Rep Website (`R-13`, `R-14`, `R-15`/`M-11`, `R-16`, `R-05`); Head Office Website (`H-01`, `H-04`)  
**Phase 2 Offline Reference:** Offline multi-branch session persistence and tablet-to-laptop sync handoff are extracted to `offline-and-sync-addendum.md` (`OS-009` AC-2).

---

## 1. Ubiquitous Language & Design Decisions

* **Agreed Range (`BR-NEW-008`):** An ordinary catalogue Range (`06-range-lifecycle-online.md`) **assigned** to a Master Location and agreed with its buyer (e.g., `"Everyday"` and `"2026 Christmas gift packs"`). A chain may hold **multiple separate Agreed Ranges**, and a product may belong to several. Guides ordering rather than restricting it (Availability and Restriction Permissions remain the only hard limits).
* **Range Review (`T12.2`):** A third Call Purpose alongside Pitch and Stock Check, proposing **whole catalogue Ranges to assign or remove** for the chain (never mutating a shared Range's product list). Saves live in state `Proposed` and enters the top of Head Office's Worklist (`H-01`) immediately.
* **Adaptive Multi-Branch Order (`R-15` / `M-11`):** One live ordering session at a Master Location. On **desktop/laptop**, renders as a keyboard-operable products $\times$ branches grid with an `"All"` row cell that preserves hand-adjusted cells (`MB006-D/E`); on **narrow viewports** (tablet/phone browser), renders as product-at-a-time `"same-for-all, then adjust"`. Both finish on the identical **Split Review** (`R-16`).
* **Ordered By / For & Capturing Rep:** Every Order split from a Multi-Branch session records `Ordered By = master`, `For = branch` (where Performance counts), and `Capturing Rep = rep` (visible to managers via `"Captured By"` in Targets & Performance).
* **Branch Order Pad (`T7.15`–`T7.16`):** At a Branch Location, each confirmed Agreed Range renders as its own expanded, collapsible section above the normal Order Pad (ordered oldest range first—everyday range first by convention; duplicate products appear once in their earliest section only).

---

## 2. User Stories

### MB-001: View a master's branches and Agreed Ranges *(Iter 9 · Must Have)*
```gherkin
Scenario 1: Master Location Hub (R-13 / T11.1)
When I open a Master Location on R-13
Then I see its live branches (Closed excluded, Temporarily Closed flagged), all confirmed Agreed Ranges, and any open Range Proposals awaiting Head Office
And "Start multi-branch order" is the single primary action, with "Record call" secondary
```

### MB-002: Record a Range Review and propose changes *(Iter 9 · Must Have)*
```gherkin
Scenario 1: Propose whole Ranges to assign or remove (R-14 / T12.2)
When I record a Call at a Master Location with Purpose "Range Review"
Then I can remove currently assigned Ranges or pick from active catalogue Ranges via "Add a range" (with "subject to head office confirmation" stated plainly)
And saving submits the Range Proposal live to the top of Head Office's Worklist (H-01)
```

### MB-003: Confirm a Range Proposal per Range *(Iter 9 · Must Have)*
```gherkin
Scenario 1: Per-Range decision on H-04
Given a Range Proposal asks to assign 2 Ranges and remove 1 Range
When Head Office confirms the 2 additions and rejects the 1 removal with reason "Contracted until year end"
Then the proposal status becomes Partly Confirmed, the confirmed Ranges appear on branch Order Pads immediately, and the rep sees the outcome and reason on the Call
```

### MB-004: See agreed products on a branch Order Pad *(Iter 9 · Must Have)*
```gherkin
Scenario 1: Stacked collapsible Agreed Range sections (R-05 / T7.15–T7.16)
Given a chain holds confirmed Agreed Ranges "Everyday" (added Jan) and "Christmas 2026" (added Sep)
When a rep opens Order Entry at any branch of that chain
Then "Everyday" and "Christmas 2026" appear as expanded, collapsible sections above the normal Order Pad in oldest-first order
And any product in both Ranges appears once, in "Everyday" only, and is not repeated below
```

### MB-005: Build Multi-Branch Order (narrow viewport / mobile) *(Iter 9 · Must Have)*
```gherkin
Scenario 1: Product-at-a-time "same-for-all, then adjust"
Given I select 10 branches on a narrow viewport (Closed excluded, Temporarily Closed flagged, all eligible ticked by default)
When I pick SPF30, enter 24 for all branches, and adjust Rathdrum to 12
Then the running summary shows "24 × 9 branches, 1 adjusted" and proceeds to Split Review (R-16)
```

### MB-006: Build Multi-Branch Order (desktop grid) *(Iter 9 · Must Have)*
```gherkin
Scenario 1: Keyboard-operable grid & "All" cell preservation (M-11 / MB006-D/E)
Given I open the Multi-Branch Grid on desktop/laptop
When I hand-adjust Rathdrum to 12 on SPF30 and then change the "All" cell for SPF30 from 24 to 36
Then the 9 unadjusted branches update to 36 while Rathdrum preserves 12 (unless explicitly overridden)
And row and column totals update live
```

### MB-007: Review the split and save *(Iter 9 · Must Have)*
```gherkin
Scenario 1: Split Review creates Draft Orders per branch (R-16)
When I open Split Review showing expandable rows per branch ("Rathdrum — 6 lines, 138 units"; zero-line branches marked "No order") and click Save
Then one ordinary Draft Order is created per non-zero branch with Ordered By = master, For = branch, and Capturing Rep = me
And each Draft Order can be edited or submitted (Pending) normally, feeding that branch's Suggested List once Accepted
```

### MB-008: Master that is also a shop *(Iter 9 · Should Have)*
```gherkin
Scenario 1: Dual-role flagship Master Location
Given a Master Location also holds stock as a shop
When I record a Call there
Then I can log its own Stock Check and Order alongside a chain Range Review or Multi-Branch Order in the same session
```