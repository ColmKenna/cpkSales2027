# 13 · Targets & Performance (Online-First Core)

**Bounded context:** Performance, within Sales Operations  
**Target release:** Iteration 12 (`TP-001`–`TP-007`, `HO-002B`)  
**Primary users:** Sales Manager (target setting, team pace, Captured By); Field Salesperson (own attainment); Head Office (Large order baseline)  
**Surfaces:** Manager Website (`M-12`, `M-13`); Rep Website (`R-10` — accessible on any connected browser; offline tablet mode remains without performance views)

---

## 1. Ubiquitous Language & Design Decisions

* **Actuals:** Sum of **gross line values** (before order-level Spend Threshold discounts) on `Accepted` Orders. `Draft`, `Pending`, `Held`, `Rejected`, and `Cancelled` orders never count toward actuals.
* **Attributed Rep:** The `Primary Rep` of the order's `For Location` at the **exact moment of Acceptance**. Attribution never moves retrospectively when territories change later.
* **Capturing Rep (`Captured By`):** The rep who physically took the order (e.g., at a Master Location for another rep's branch). Shown to managers on `M-13` separately from Attributed actuals; never mixed into `R-10` for other reps' Locations.
* **Performance is measured per Location:** Targets and actuals roll up from branches to a Master Location (`Chain Roll-up`), never to a Customer as a whole.
* **Blank $\neq$ Zero:** Leaving a rep's target blank for a period or Range means "no target set", never €0. No stored team-level target exists; the running total on `M-12` is feedback only.
* **Unfulfilled Note:** Informational note on `R-10` (`"€1,240 of this is on orders not yet fully despatched"`) that never reduces actuals.
* **Large Baseline:** Supplied from Location/Range targets (or prior-year fallback) to power `HO-002`'s `Large` order annotation.

---

## 2. User Stories

### TP-001: Set rep targets for a period *(Iter 12 · Must Have)*
* **Story:** As a Sales Manager, I want to set value and/or unit targets for all my reps on one screen with a running total and carry-forward option so that period planning is fast.

```gherkin
Scenario 1: Single-screen target entry (M-12)
When I open Set Targets (M-12) for Q4
Then I see all reps on one screen with value and/or unit fields, a live running total as feedback only, and a carry-forward confirmation option from the prior period
```

### TP-002: Set rep targets for a Range *(Iter 12 · Must Have)*
* **Story:** As a Sales Manager, I want to set Rep–Range Targets per Range and period so that reps focus on seasonal launches.

```gherkin
Scenario 1: Blank != Zero
When I set a "Summer 2027" Range target for 4 of 6 reps and leave 2 blank
Then only the 4 reps have a Range target; the 2 blank reps show no target rather than €0
```

### TP-003: Set a Location or chain target *(Iter 12 · Should Have)*
* **Story:** As a Sales Manager, I want to set Location Targets with automatic Chain Roll-up on Master Locations so that key accounts are tracked accurately.

```gherkin
Scenario 1: Chain Roll-up without Customer aggregation
Given Hickey's Head Office has 12 branches with Location Targets
When I view Hickey's Head Office on M-12
Then I see the automatic Chain Roll-up of its branches, with no Customer-level roll-up across unrelated Locations
```

### TP-004: See my targets and how I'm doing *(Iter 12 · Must Have)*
* **Story:** As a Field Salesperson, I want to see my own targets, actuals, and per-Location breakdown on the Rep Website so that I know where to focus.

```gherkin
Scenario 1: Rep Performance view (R-10)
When Colm opens Rep Performance (R-10) on any connected browser
Then he sees overall progress ("€26,400 of €40,000 · 66% · 5 weeks left"), each Range target separately, per-Location breakdown sorted lowest % attainment first, and the Unfulfilled Note
And no team totals or Captured By figures for other reps' Locations are shown
```

### TP-005: Watch the team against target *(Iter 12 · Must Have)*
* **Story:** As a Sales Manager, I want a team overview ordered furthest behind pace first so that I spot coaching needs immediately.

```gherkin
Scenario 1: Pace-ordered overview (M-13)
When Fiona opens Manager Performance Overview (M-13)
Then reps are ordered furthest behind pace first (toggling between percentage points behind and € behind, with Units targets in a separate section)
```

### TP-006: See what a rep captured vs attributed *(Iter 12 · Should Have)*
* **Story:** As a Sales Manager, I want a `"Captured By"` view showing orders a rep actually took regardless of Location attribution so that central chain sellers are recognized.

```gherkin
Scenario 1: Attributed vs Captured separation
When Fiona switches to "Captured By" on M-13
Then she sees orders captured by Colm (including Multi-Branch orders for Aoife's branches) clearly separated from his Attributed actuals
```

### TP-007: Supply the Large Baseline *(Iter 12 · Should Have)*
* **Story:** As a Head Office User, I want Location/Range targets (or prior-year fallback) to supply the `Large Baseline` so that unusually large orders carry a plain-sentence annotation on `H-02`.

```gherkin
Scenario 1: Baseline feeds HO-002B
Given Murphy's Rathdrum has a monthly target (or prior-year baseline) of €1,000
When an order for €3,200 is submitted
Then TP-007 supplies the baseline so H-02 renders "3.2× expected pace for October"
```