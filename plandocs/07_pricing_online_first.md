# 07 · Pricing (Online-First Core)

**Bounded context:** Pricing, within Ordering  
**Target release:** Iteration 5 (`PR-001`–`PR-007`, `PR-009`; legacy `PR-008` superseded by `PR-007` per `BR-NEW-002`)  
**Primary users:** Head Office User (tiers, breaks); Sales Manager (commercial policy allowances); Field Salesperson (quoting, overrides, FOC)  
**Surfaces:** Head Office Website (`H-20`–`H-22`); Rep Website (`R-04`, `R-05`, `R-06`); Customer Self-Service (`C-04`, `C-05`)  
**Phase 2 Offline Reference:** On-device pricing/allowance calculation from the Morning Snapshot is extracted to `offline-and-sync-addendum.md` (`OS-009`).

---

## 1. Ubiquitous Language & Design Decisions

* **Base Price:** Standard list price (exclusive of tax) maintained in `02-product-management-online.md`. Fallback when nothing better applies.
* **Price Tier:** A named commercial grouping (`"Tier A"`, `"Suncare Deal 2027"`) assigned to a **Customer** (inherited by all its Locations). A Customer may hold **multiple tiers**.
  * **Percentage tier:** Default % off Base Price with optional per-product overrides (% or fixed). Tracks Base Price changes automatically.
  * **Price-list tier:** Fixed prices for named products; unlisted products fall back to Base Price.
* **Quantity Break:** Price applying from a quantity upward for *Each* (e.g., 10 for €20) and *measure-based* products (e.g., 10 kg for €10). Set on the product.
* **Best Price Wins (Live Server-Side):** Evaluated at the line's current quantity across Base Price, every Customer Tier, any Quantity Break, and any live Promotion (`08-promotions-online.md`). **Lowest Candidate Price wins**; prices never compound.
* **Break Prompt:** Line-level prompt relative to current quantity in money terms (`"2 more for €2.00 each — save €4.00 on 10"`).
* **Price Override (`BR-NEW-002`):** Rep-entered price **lower than resolved price only**, with a reason, **applied immediately within the rep's discount allowance** (no head-office approval; supersedes `PR-008`). Floor price is shown upfront; blocked lines explain why in customer-ready wording.
  * *Allowance stacking rules:* (1) Base = best non-promotional price (tier, list, or quantity break); (2) No promotion → down to allowance % off base; (3) Promotion $\le$ allowance → rep discount stacks on promotion price; (4) Promotion $>$ allowance → no stacking, but rep can still reach allowance % off base if lower than promotion; (5) Buy X Get Y, Bundle, Mix & Match → never take a rep discount; (6) Spend Threshold → qualifies before rep discounts.
* **Free of Charge (FOC) Line (`BR-NEW-003`):** Permitted **only on `Discontinuing` products** within the rep's monthly FOC quantity allowance. Applied immediately as an ordinary €0.00 order line (no head-office approval). Reducing, removing, or auto-removing an unavailable FOC line returns its quantity to the rep's monthly allowance immediately.

---

## 2. User Stories

### PR-001: Create a Price Tier *(Iter 5 · Must Have)*
* **Story:** As a Head Office User, I want to create percentage-off or fixed-price Price Tiers so that commercial agreements are reusable across Customers.

```gherkin
Scenario 1: Percentage tier with per-product override
When I create "Tier A" at 10% off Base Price with a fixed override of €8.50 on SPF30
Then all products resolve at 10% off Base except SPF30 at €8.50

Scenario 2: Price-list tier
When I create "Suncare Deal" with fixed prices on 12 products
Then those 12 resolve at their fixed prices and unlisted products fall back to Base Price
```

### PR-002: See when a fixed tier price has drifted *(Iter 5 · Should Have)*
* **Story:** As a Head Office User, I want fixed tier prices flagged when the underlying Base Price changes so that margins don't erode silently.

```gherkin
Scenario 1: Drift indicator
Given SPF30 has fixed tier price €9.00 and its Base Price rises from €10.00 to €12.00
When I view the Price Tier on H-20
Then SPF30 displays a Drift Indicator showing its new effective discount (25% off current Base)
```

### PR-003: Assign tiers to a Customer *(Iter 5 · Must Have)*
* **Story:** As a Head Office User, I want to assign one or more Price Tiers to a Customer so that all of its Locations inherit those terms immediately.

```gherkin
Scenario 1: Multi-tier inheritance
When I assign "Tier A" and "Suncare Deal" to Customer "Murphy Group" on H-21
Then all Murphy Group Locations evaluate against both tiers immediately, with a sample price preview shown on save
```

### PR-004: Set quantity breaks on a product *(Iter 5 · Must Have)*
* **Story:** As a Head Office User, I want to set quantity breaks on Each and measure-based products so that larger line quantities earn better unit prices.

```gherkin
Scenario 1: Configure breaks & unreachable warning
When I add breaks "10+ at €2.00" and "30+ at €1.75" on H-22
Then the breaks save and apply live; entering a break priced higher than a lower tier/break shows a warning that it may never apply
```

### PR-005: See and understand the price on a line *(Iter 5 · Must Have)*
* **Story:** As a Field Salesperson, I want every order line to show its live resolved price, winning source, and full candidate breakdown on tap so that I can explain any quote confidently.

```gherkin
Scenario 1: Best Price Wins & runner-up
Given SPF30 has Base €12.00, Tier A €11.20, and Autumn Promotion €9.99
When I view SPF30 on Order Entry (R-05)
Then the line shows "€9.99 — Autumn promotion (better than your tier price €11.20)"

Scenario 2: Candidate breakdown sheet
When I tap the price on the line
Then a breakdown lists all Candidate Prices (Base, Customer Tiers, Quantity Breaks, Promotions) with the winner marked
```

### PR-006: Be prompted when a break is within reach *(Iter 5 · Should Have)*
* **Story:** As a Field Salesperson, I want a live Break Prompt in money terms when a line is close to a quantity break so that I can upsell naturally.

```gherkin
Scenario 1: Live Break Prompt
Given SPF30 has a break at 10+ for €2.00 each (currently €2.40 each at qty 8)
When I enter qty 8 in the Order Pad or quantity popover
Then the line displays "2 more for €2.00 each — save €4.00 on 10"
```

### PR-007: Apply a price override within discount allowance *(Iter 5 · Must Have — supersedes PR-008)*
* **Story:** As a Field Salesperson, I want to apply a lower Price Override (with reason) within my discount allowance immediately so that I can close deals on the spot without waiting for head office.

```gherkin
Scenario 1: Override within allowance
Given my discount allowance permits down to €9.00 on SPF30 (resolved €10.00)
When I open Price Override, see the €9.00 floor upfront, enter €9.25 with reason "Match local competitor", and click Apply
Then €9.25 applies immediately with no approval required

Scenario 2: Reject higher price or below floor
When I enter €10.50 (above resolved) or €8.50 (below floor)
Then Apply is blocked with a clear message; if blocked by a non-discountable promotion, a customer-ready explanation is shown

Scenario 3: Editable while Draft or Pending
Given an order with a Price Override is Draft or Pending (before cut-off)
When the Capturing Rep edits or removes the override
Then the line updates live
```

### PR-009: Give a discontinuing product free of charge within allowance *(Iter 5 · Should Have)*
* **Story:** As a Field Salesperson, I want to add a €0.00 FOC line on a `Discontinuing` product within my monthly allowance so that I can clear ending stock smoothly.

```gherkin
Scenario 1: Apply FOC on Discontinuing product
Given SPF30 is Discontinuing and I have 12 FOC units remaining this calendar month
When I add 4 units FOC on R-05
Then an ordinary €0.00 line is added immediately and my remaining monthly allowance drops to 8

Scenario 2: Non-Discontinuing blocked
Given a product is Active or Run-out
Then the FOC option is not offered

Scenario 3: Immediate allowance return
When an FOC line is reduced, removed, or automatically removed as Unavailable at cut-off
Then its quantity returns to my monthly FOC allowance immediately
```