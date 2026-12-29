# 14 · Customer Self-Service (Online-First Core)

**Bounded context:** Self-Service, within Ordering  
**Target release:** Iteration 13 (`SS-001`–`SS-009`, `HO-006b`, `A1-001D`, `A1-002C`)  
**Primary users:** Customer User (shop buyer or chain head-office buyer); Field Salesperson & Sales Manager (account creation & approvals)  
**Surfaces:** Customer Self-Service Web & Online-Only App (`C-01`–`C-09`); Rep Website (`R-01`, `R-03`); Manager Website (`M-07`, `M-17`)  
**Phase 2 Offline Reference:** Background tablet sync for expired-invite requests (`C1.5`/`C1.7`) is extracted to `offline-and-sync-addendum.md` (`OS-009` AC-5).

---

## 1. Ubiquitous Language & Design Decisions

* **No self-registration:** Customer User accounts are always created by a Field Salesperson (from `R-03`, approved by Manager on `M-17`) or directly by a Sales Manager (from `M-07`, no approval). One login per Contact; marking a Contact Inactive suspends their login immediately.
* **Zero internal vocabulary & live figures:** Customer screens never expose tier names, candidate price breakdowns, `Capturing Rep`, `Ordered By`, or `"as of sync"` hedging. Customer Users cannot apply Price Overrides or FOC lines.
* **Ordering Scope:** A Customer User can order for all Locations linked to their Contact (plus all active branches if linked to a Master Location; Closed excluded, Temporarily Closed flagged).
* **Usual Products (`C-09`) & Curated Catalogue (`C-03`):** Landing page shows products ordered on 2+ of this Customer User's own orders in the last 6 months. Category browse defaults to `"Your catalogue"` with a same-page `"All products"` toggle; search returns curated matches first, other permitted matches below, and hides Restricted Products completely.
* **Multi-Branch Grid (`C-05`, `BR-NEW-008`):** Reuses the `R-15`/`M-11` grid for chain buyers with a dropdown for multiple confirmed Agreed Ranges, per-buyer personal default, pinned entered rows across range switches, branch-removal guard, and mobile product-at-a-time fallback.
* **Self-service attribution:** Customer-placed orders attribute to the `For Location`'s `Primary Rep` at acceptance and have no `Capturing Rep`.

---

## 2. User Stories

### SS-001: Create a Customer User account *(Iter 13 · Must Have)*
```gherkin
Scenario 1: Rep creates account (requires Manager approval on M-17)
When Colm taps a Contact on R-03 Location Hub and chooses "Set up online ordering"
Then the request queues to the Sales Manager on M-17 (with email link); if declined with a reason, Colm sees it live in R-01 Home's "Customer requests" section

Scenario 2: Manager creates account directly
When Fiona creates a Customer User from M-07 Location Coverage
Then the invitation sends immediately with no approval step
```

### SS-002: Accept an invitation and sign in *(Iter 13 · Must Have)*
```gherkin
Scenario 1: Set password & expired-invite re-request (C-01)
When Mary follows a valid invitation link and sets her password
Then she signs in to Customer Self-Service immediately
When her invitation has expired and she clicks "Request a new invitation"
Then a deduplicated request appears live on her Location's rep Home (R-01 "Customer requests") or Manager M-17 if unassigned
```

### SS-003: See and choose my Locations *(Iter 13 · Must Have)*
```gherkin
Scenario 1: Location picker & head-office scope (C-02)
Given Mary is linked to 1 Location
Then C-02 is skipped and she lands directly on Usual Products (C-09)
Given a buyer is linked to a Master Location with 12 branches
Then C-02 offers single-branch selection or "Order for multiple branches" (C-05)
```

### SS-004: Find products (usual products, curated browse & search) *(Iter 13 · Must Have)*
```gherkin
Scenario 1: Usual products, curated toggle, & unified search (C-09 / C-03)
When Mary opens C-09
Then she sees products ordered on 2+ of her own orders in the last 6 months
When she browses categories on C-03, "Your catalogue" is selected by default with a same-page "All products" toggle
And searching returns curated matches first, other permitted products below, live availability/Replacements, and zero Restricted Products
```

### SS-005: Place an order for one Location *(Iter 13 · Must Have)*
```gherkin
Scenario 1: Single-Location checkout (C-04)
When Mary builds and places an order on C-04
Then each line shows her live resolved price (with Break Prompts and Offer Summary, but no tier names, price breakdowns, overrides, or FOC)
And submitting creates a Pending Order entering the daily cut-off pipeline (HO-008)
```

### SS-006: Order for several branches at once (`C-05`) *(Iter 13 · Must Have)*
```gherkin
Scenario 1: Multi-Branch Grid with multiple Agreed Ranges (C-05 / BR-NEW-008)
Given Hickey's holds confirmed Agreed Ranges "Everyday" and "2026 Christmas gift packs"
When a chain buyer opens C-05 on desktop/laptop
Then they can switch ranges via dropdown (optionally saving a personal default), entered rows stay pinned at the top across range switches without duplication, and removing a branch is blocked while it holds quantities (opening its rows for correction)
And on mobile, entry adapts to product-at-a-time with the same branch-order review
```

### SS-007: Post-placement order handling & contact details *(Iter 13 · Must Have)*
```gherkin
Scenario 1: Post-placement contact details & Pending policy
When Mary places an order
Then the confirmation and Order Detail display the company phone number and email beside the order reference (and enforce the configured pre-cut-off edit/cancel policy)
```

### SS-008: See order history and what has been sent *(Iter 13 · Must Have)*
```gherkin
Scenario 1: Scoped history & chain wrapper (C-06)
When a chain buyer opens Order History (C-06)
Then they see all orders for their scoped Locations (own, colleagues', and rep's) with live despatch/outstanding figures
And multi-branch submissions appear as an expandable chain wrapper (flattening to individual branch orders when filtered to one branch)
```

### SS-009: Repeat a past order *(Iter 13 · Must Have)*
```gherkin
Scenario 1: Whole or selective Repeat prefill (C-07)
When Mary chooses Repeat (all or selected lines) on a past order
Then lines prefill into her current unplaced order at fresh live prices (never auto-submitting)
And Unavailable items are listed with Replacements while Temporarily Unavailable items show "Back in stock around [date]"
```