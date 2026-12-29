# 12 · Stock Allocation (Online-First Core)

**Bounded context:** Stock Allocation, within Ordering  
**Target release:** Iteration 11 (`SA-001`–`SA-005`)  
**Primary user:** Head Office User  
**Surfaces:** Head Office Website (`H-08` Short Products, `H-09` Stock Entry, `H-10` Allocation View, `H-11` Release Confirmation); status reflected live on Rep Website (`R-06`) and Customer Self-Service (`C-06`)  
**Phase 2 Offline Reference:** Offline snapshot spike is tracked exclusively in `offline-and-sync-addendum.md` §6 as a Phase 2 prerequisite.

---

## 1. Ubiquitous Language & Design Decisions

* **Short Product:** Any product where total `Outstanding` across waiting orders exceeds available `On Hand` stock. `H-08` is an exception-only queue ordered by pressure (number of waiting orders and oldest waiting age).
* **On Hand & Incoming:** Stock figures entered by Head Office (`H-09`) in the product's Unit of Measure (supporting decimal measures). Designed as a feed-ready seam for future warehouse integration.
* **Waiting Order:** An `Accepted` (or `Held` for shortfall) order with an `Outstanding` quantity on a Short Product. Cancelled orders automatically leave allocation pools.
* **Sole Blocker:** A Waiting Order for which this Short Product is the *only* remaining blocker preventing the entire order from completing. Prioritized first in the `Proposed Split`.
* **Proposed Split:** System-calculated complete-what-you-can allocation (Sole Blockers first, then oldest orders first). Every line is adjustable by Head Office; a live header shows `"3 orders complete, 2 still short"`.
* **Passed Over:** Explicit marker on a Waiting Order that received 0 units in a previous release for this product, ensuring Head Office does not repeatedly starve the same customer.
* **Partial Release:** Releasing allocated quantities to the warehouse per order or all together (`H-11`). Orders move to `Accepted, partly despatched` as warehouse despatches are recorded. Closed locations are guarded, and Run-out products respect `Remaining` caps.
* **Draft Allocation:** Unreleased allocation work saved across sessions. Surfacing new waiting orders and blocking release if stock drops below the allocated total (`Over-allocated`).

---

## 2. User Stories

### SA-001: See which products are short *(Iter 11 · Must Have)*
* **Story:** As a Head Office User, I want an exception-only list of Short Products ordered by pressure so that I focus immediately on the shortages blocking the most customers.

```gherkin
Scenario 1: Short Products list (H-08)
Given 3 products have Outstanding quantities exceeding On Hand stock
When I open Short Products (H-08)
Then I see those 3 products ordered by waiting-order count and oldest waiting age
And when no products are short, H-08 displays "No products are short"
```

### SA-002: Record what is on hand and what is coming *(Iter 11 · Must Have)*
* **Story:** As a Head Office User, I want to enter `On Hand` and dated `Incoming` deliveries in each product's Unit of Measure so that allocation pools reflect real warehouse stock.

```gherkin
Scenario 1: Enter On Hand and Incoming (H-09)
When I enter On Hand 120 and Incoming 200 arriving 28 Oct for SPF30 (or 45.5 kg for a measure-based product)
Then the available allocation pool updates live immediately
```

### SA-003: Allocate a short product across waiting orders *(Iter 11 · Must Have)*
* **Story:** As a Head Office User, I want a complete-what-you-can Proposed Split that prioritizes Sole Blockers and oldest orders—while letting me adjust every line—so that scarce stock is divided deliberately.

```gherkin
Scenario 1: Proposed Split & live header (H-10)
Given 5 Waiting Orders need 180 units of SPF30 and 120 are On Hand
When I open Allocation View (H-10)
Then Proposed Split prioritizes Sole Blockers first, then oldest orders, flags any previously Passed Over order, and shows live "3 orders complete, 2 still short"

Scenario 2: Adjust pools & lines
When I manually adjust an order's allocated quantity or include an Incoming delivery pool
Then the remaining pool and "orders complete" header recalculate live
```

### SA-004: Release an allocation *(Iter 11 · Must Have)*
* **Story:** As a Head Office User, I want to release allocated stock per order or all together as a Partial Release so that the warehouse ships what is ready immediately.

```gherkin
Scenario 1: Partial Release (H-11)
When I release allocated quantities on H-11
Then the released quantities queue to the warehouse, unallocated quantities stay Outstanding, and reps and customers see live "Accepted, partly despatched" status once shipped

Scenario 2: Closed-location guard & Run-out cap
Given a Waiting Order's Location has since been permanently Closed, or a Run-out product's Remaining cap is exceeded
Then H-11 flags the exception before release
```

### SA-005: Pick up an allocation later *(Iter 11 · Should Have)*
* **Story:** As a Head Office User, I want unreleased Draft Allocations persisted across sessions so that I can pause and resume complex splits safely.

```gherkin
Scenario 1: Resume Draft Allocation & Over-allocated guard
Given I saved a Draft Allocation for 120 units and On Hand later drops to 100 (or a new Waiting Order arrives)
When I reopen H-10
Then new Waiting Orders are surfaced at the top, and Release is blocked with an "Over-allocated" flag until the total is brought within 100
```