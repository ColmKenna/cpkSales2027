# 06 · Range Lifecycle (Online-First Core)

**Bounded context:** Product Catalogue — Range and product availability lifecycle  
**Target release:** Iteration 2 (`RL-001`–`RL-011`)  
**Primary user:** Head Office User (usually also a Sales Manager)  
**Surfaces:** Head Office Website (`H-13`, `H-14`, `H-18`, `H-19`); consumed live by Rep Website (`R-04`, `R-05`) and Customer Self-Service (`C-03`, `C-04`)  
**Phase 2 Offline Reference:** Offline Run-out oversell and `"as of [date] sync"` hedging are extracted to `offline-and-sync-addendum.md` (`OS-004`, `OS-009`).

---

## 1. Ubiquitous Language & Design Decisions

* **Range:** A named commercial grouping of products (e.g., `"Summer 2027"`, `"Core Stock"`). States: `Active` or `Archived`.
* **Any-Active-Range rule:** A product stays orderable while it belongs to at least one Active Range (unless directly retired) or is unranged. Archiving a Range only makes a product `Unavailable` if it sits in no other Active Range.
* **Availability State (Live):**
  * **Active** — Orderable normally.
  * **Discontinuing** — Orderable; flagged `"Being discontinued — replaced by [Replacement]"` with direct Replacements.
  * **Run-out** — Orderable while `Run-out Quantity` lasts; flagged `"Limited stock, no restock — not guaranteed until confirmed by head office. About N left"`, with direct Replacements.
  * **Temporarily Unavailable** — Not orderable now, coming back, with an optional `Expected Back` date (`"Back in stock around 25 October"` or `"Temporarily out of stock"`). Countable in Stock Checks; retains its Ranges, price, and Replacements.
  * **Unavailable** — Not orderable, gone for good (caused by having no Active Range or by Direct Retirement). Countable in Stock Checks.
* **Run-out Quantity & Remaining (Live):** `Run-out Quantity` is entered by Head Office in the product's Unit of Measure. `Remaining` is live: `Run-out Quantity` minus quantities on `Accepted` and `Pending` orders since the run-out began. Rejecting or cancelling an order releases its quantity. Reaching zero flips the product to `Unavailable` immediately.
* **Replacement:** A bidirectional link (`Replaces` / `Replaced by`) between ordinary products. Multiple direct Replacements allowed; self-links rejected. Displayed to reps and customers only once the old product leaves `Active`.
* **Impact:** Shown before archiving a Range or directly retiring a product: Locations stocking it (last Stock Check $> 0$), Accepted orders in the last 30 days, and open orders (`Draft`, `Pending`) containing it.
* **Open orders go through (`Valid when captured`, `BR-NEW-006`):** Lines captured while a product was orderable are processed regardless of later archive, retirement, temporary unavailability, or run-out exhaustion (automatic dispositions apply at cut-off per `05-head-office-order-processing-online.md`).

---

## 2. User Stories

### RL-001: Create a Range and fill by filter-and-select *(Iter 2 · Must Have)*
* **Story:** As a Head Office User, I want to create an Active Range by filtering Category, Brand, and Supplier and selecting matching products so that seasonal catalogues are built quickly.

```gherkin
Scenario 1: Filter -> Review -> Apply
When I create Range "Summer 2027", filter by Category "Suncare" and Brand "SunCo", untick 2 exceptions, and save
Then "Summer 2027" is Active with the selected products and appears live on assigned reps' Order Pads

Scenario 2: Duplicate Range name rejected
When I enter a Range name that already exists among Active Ranges
Then save is blocked with a clear duplicate-name message
```

### RL-002: Copy a Range *(Iter 2 · Should Have)*
* **Story:** As a Head Office User, I want to copy an existing Range into a new Active Range so that a returning season starts from last year's list without overwriting history.

```gherkin
Scenario 1: Copy archived or active Range
When I choose Copy on "Summer 2026" and name it "Summer 2027"
Then "Summer 2027" is created as Active with the same products while "Summer 2026" remains unchanged
```

### RL-003: Add product to Range from product screen *(Iter 2 · Should Have)*
* **Story:** As a Head Office User, I want to assign or create Ranges inline from the Product Record so that onboarding a new SKU takes one screen.

```gherkin
Scenario 1: Assign existing or new Range inline
When I open Product Record (H-13) and add SPF30 to "Summer 2027" (or create a new Active Range inline)
Then SPF30 belongs to that Range immediately
```

### RL-004: Remove a product from a Range *(Iter 2 · Must Have)*
* **Story:** As a Head Office User, I want to remove a product from a Range with a warning if that leaves it in zero Active Ranges so that I never take a product off sale by accident.

```gherkin
Scenario 1: Product stays on sale via another Active Range
Given SPF30 belongs to "Summer 2027" and "Core Stock"
When I remove SPF30 from "Summer 2027"
Then it is removed immediately and stays Active via "Core Stock"

Scenario 2: Last Active Range warning
Given SPF30 belongs only to "Summer 2027"
When I remove SPF30 from "Summer 2027"
Then the UI warns that SPF30 will become Unavailable immediately and asks to confirm
```

### RL-005: Archive a Range with impact shown *(Iter 2 · Must Have)*
* **Story:** As a Head Office User, I want to see the exact impact before archiving a Range so that I know which products go off sale and can link Replacements on the spot.

```gherkin
Scenario 1: Impact confirmation (H-19)
When I choose Archive on "Summer 2026"
Then H-19 shows "38 products become Unavailable · 20 stay on sale via other ranges · 3 open orders will still be processed"
And the 38 products are ranked by Locations stocking them and recent orders, with inline Replacement linking

Scenario 2: Archive executes live
When I confirm Archive
Then "Summer 2026" becomes Archived, the 38 products become Unavailable live immediately, and open Pending Orders continue under valid-when-captured
```

### RL-006: Un-archive a Range *(Iter 2 · Should Have)*
* **Story:** As a Head Office User, I want to un-archive a Range quickly to recover from a mistake without overriding Direct Retirements.

```gherkin
Scenario 1: Un-archive restores availability
Given "Summer 2026" was archived recently and 2 of its products were Directly Retired
When I choose Un-archive on "Summer 2026"
Then "Summer 2026" becomes Active, its non-retired products become Active live, and the 2 Directly Retired products remain Unavailable
```

### RL-007: Mark a product Discontinuing *(Iter 2 · Must Have)*
* **Story:** As a Head Office User, I want to mark a product `Discontinuing` so that reps and customers see it is ending and can transition to its Replacement.

```gherkin
Scenario 1: Mark Discontinuing live
When I move SPF30 to Discontinuing on H-14
Then SPF30 remains orderable immediately on Rep Website and Self-Service, flagged "Being discontinued — replaced by SPF30 v2 200ml"
And Discontinuing enables Free-of-Charge (FOC) clearance lines (PR-009)
```

### RL-008: Put a product into Run-out with quantity *(Iter 2 · Must Have)*
* **Story:** As a Head Office User, I want to set a `Run-out Quantity` so that reps can sell remaining stock with a live estimate until it runs out.

```gherkin
Scenario 1: Enter Run-out
When I move SPF30 to Run-out with Run-out Quantity 340
Then reps see "Limited stock, no restock — not guaranteed until confirmed by head office. About 340 left" live

Scenario 2: Live Remaining updates & exhaustion
Given SPF30 has Remaining 40
When Pending and Accepted orders total 40
Then Remaining reaches 0 and SPF30 flips to Unavailable immediately

Scenario 3: Concurrent oversell
Given two orders submit simultaneously pushing Remaining to -20
Then both orders are accepted under valid-when-captured and the oversold quantity routes to Head Office / Stock Allocation
```

### RL-008b: Mark a product Temporarily Unavailable *(Iter 2 · Must Have)*
* **Story:** As a Head Office User, I want to mark a product `Temporarily Unavailable` with an optional `Expected Back` date so that reps and customers know when it is returning.

```gherkin
Scenario 1: Set Temporarily Unavailable with Expected Back date
When I mark SPF30 Temporarily Unavailable with Expected Back 25 Oct
Then both reps and customers see "Back in stock around 25 October" live (no sync time hedge)
And SPF30 cannot be added to new orders but remains countable in Stock Checks

Scenario 2: Extend date or return to Active
When I extend Expected Back to 10 Nov or return SPF30 to Active
Then the updated date or Active state reflects live immediately
```

### RL-009: Retire a product directly *(Iter 2 · Must Have)*
* **Story:** As a Head Office User, I want to directly retire a single SKU regardless of its Active Ranges, with impact preview.

```gherkin
Scenario 1: Direct Retirement with impact
When I choose Retire directly on SPF30 (H-14)
Then I see Locations stocking it, 30-day orders, and open Draft/Pending orders, plus inline Replacement linking
And on confirm SPF30 becomes Unavailable live immediately across all Ranges
```

### RL-010: Link Replacements from either end *(Iter 2 · Must Have)*
* **Story:** As a Head Office User, I want bidirectional Replacement links so that transitions are visible from both the old and new product.

```gherkin
Scenario 1: Bidirectional link & self-link guard
When I link SPF30 -> Replaced by SPF30 v2 200ml
Then SPF30 shows "Replaced by SPF30 v2 200ml" and SPF30 v2 200ml shows "Replaces SPF30"
And attempting to link a product to itself is rejected
```

### RL-011: Browse Ranges by status *(Iter 2 · Should Have)*
* **Story:** As a Head Office User, I want to browse Active and Archived Ranges with available/unavailable product counts so that I can audit the catalogue at a glance.

```gherkin
Scenario 1: Range list counts
When I open Range List (H-18)
Then Active Ranges show by default with total, available, and unavailable product counts, and Archived Ranges are accessible via filter
```