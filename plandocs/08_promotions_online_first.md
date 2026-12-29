# 08 · Promotions (Online-First Core)

**Bounded context:** Promotions, within Pricing  
**Target release:** Iteration 6 (`PO-001`–`PO-008`)  
**Primary users:** Head Office User (setup & calendar); Field Salesperson & Customer User (live offer application & Offer Summary)  
**Surfaces:** Head Office Website (`H-23`, `H-24`); Rep Website (`R-05`); Customer Self-Service (`C-04`, `C-05`)  
**Phase 2 Offline Reference:** On-device promotion evaluation from the Morning Snapshot is extracted to `offline-and-sync-addendum.md` (`OS-009`).

---

## 1. Ubiquitous Language & Design Decisions

* **Four Promotion Shapes:**
  1. **Buy X Get Y** — Buy a qualifying quantity of a product or Range to receive a reward product free or at a discounted price (with optional repeat cap).
  2. **Bundle** — Fixed set of specific products bought together for a bundle price.
  3. **Mix & Match** — Buy any $N$ items from a defined Category/Range/product set for a fixed price (matches highest-priced eligible items first to give the customer the best saving).
  4. **Spend Threshold** — Order-level discount when order subtotal reaches a threshold. Qualification is checked against resolved prices *before* rep Price Overrides (`PM007-A`), and gross line values remain untouched for product/range performance actuals.
* **Whole-day periods:** Promotions run in whole-day start/end dates for clean trading-calendar hygiene and forward compatibility with Phase 2 offline snapshots. Scheduled promotions activate automatically on the server at start-of-day; live promotions support `End early`.
* **Overlap Warning:** When adding a product to a promotion on `H-24`, the system checks competing live/scheduled promotions and warns specifically when another offer beats it.
* **Offer Summary (Live):** Shown on Order Entry (`R-05` / `C-04`): applied offers and total savings, offers within reach (actionable upsell prompts), and any offer lost because of an edit.

---

## 2. User Stories

### PO-001: Create a Buy X get Y promotion *(Iter 6 · Must Have)*
* **Story:** As a Head Office User, I want to create Buy X Get Y promotions (single product or Range trigger, free or discounted reward) so that reps can run tactical volume deals.

```gherkin
Scenario 1: Configure Buy X Get Y
When I create "Buy 10 SPF30, get 2 Aftersun free" on H-24 with an optional max-repeats cap
Then qualifying orders automatically apply the reward live on R-05 and C-04
```

### PO-002: Create a Bundle promotion *(Iter 6 · Should Have)*
* **Story:** As a Head Office User, I want to create fixed-set Bundle promotions so that themed multi-SKU packs price automatically when all items are on the order.

```gherkin
Scenario 1: Fixed-set Bundle
When I create Bundle "Summer Starter" (1× SPF30 + 1× Aftersun + 1× Lip Balm for €18.00)
Then an order containing all three lines automatically applies the €18.00 bundle saving
```

### PO-003: Create a Mix and Match promotion *(Iter 6 · Should Have)*
* **Story:** As a Head Office User, I want to create Mix & Match promotions ("any N from set for price") that match the customer's highest-priced items first.

```gherkin
Scenario 1: Best-for-customer matching
Given "Any 3 from Suncare Range for €25.00"
When an order contains 4 eligible items priced €12, €11, €10, and €6
Then the €12, €11, and €10 items match the €25.00 offer (saving €8.00) and the €6 item prices normally
```

### PO-004: Create a Spend Threshold promotion *(Iter 6 · Should Have)*
* **Story:** As a Head Office User, I want to create order-level Spend Threshold discounts without distorting product-level sales actuals.

```gherkin
Scenario 1: Spend Threshold qualification & gross line preservation
Given "Spend €500, get €25 off"
When an order's resolved subtotal reaches €510 (even if a rep Price Override lowers final total to €490)
Then the €25 order discount applies (PM007-A) and each product line retains its gross value for Performance actuals
```

### PO-005: Set a promotion's audience and period *(Iter 6 · Must Have)*
* **Story:** As a Head Office User, I want to target promotions to all customers, specific Price Tiers, or specific Customers over whole-day periods with an `End early` control.

```gherkin
Scenario 1: Scheduled activation & End early
When I schedule a promotion for "Tier A" from 1 Oct to 31 Oct
Then it activates automatically on the server on 1 Oct for Tier A Customers only
And clicking "End early" stops it immediately for new/Draft orders while leaving submitted orders intact
```

### PO-006: Be warned when product is already in other promotions *(Iter 6 · Should Have)*
* **Story:** As a Head Office User, I want specific overlap warnings when adding a product to a promotion so that I don't launch an offer that can never win.

```gherkin
Scenario 1: Overlap warning
Given SPF30 is already in a live promotion at €9.50
When I add SPF30 to a new promotion at €9.99 on H-24
Then H-24 warns that the existing €9.50 promotion will beat €9.99 under Best Price Wins
```

### PO-007: Understand offers on an order *(Iter 6 · Must Have)*
* **Story:** As a Field Salesperson, I want a live Offer Summary on Order Entry showing applied offers, offers within reach, and lost offers so that I can maximize customer value.

```gherkin
Scenario 1: Applied, within-reach, and lost offers
When I build an order on R-05
Then the Offer Summary displays applied offers with € savings, prompts for offers within reach (e.g. "Add €40 more for €25 off"), and alerts if reducing a quantity removes a previously qualified offer
```

### PO-008: Browse and manage promotions *(Iter 6 · Should Have)*
* **Story:** As a Head Office User, I want to browse Live, Scheduled, and Ended promotions with `"Cannot apply"` flags when required SKUs are Unavailable.

```gherkin
Scenario 1: Trading calendar & unavailable SKU flag
When I open Promotion List (H-23)
Then Live promotions show by default (with Scheduled and Ended filters), displaying shape, audience, period, product count, and a "Cannot apply" flag if a required product is Unavailable
```