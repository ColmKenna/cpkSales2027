# 02 · Product Management (Online-First Core)

**Bounded context:** Product Catalogue  
**Target releases:** MVP (`PM-001`, `PM-002A`, `PM-005A`, `PM-008A`) & Iteration 1 (`PM-002B`, `PM-003`, `PM-004`, `PM-005B`, `PM-006`, `PM-007`, `PM-008B`, `PM-009`, `PM-010`)  
**Surfaces:** Head Office Website (`H-12`, `H-13`, `H-15`, `H-16`, `H-17`); read live by Rep Website (`R-04`, `R-05`)

---

## 1. Ubiquitous Language & Design Decisions
* **Product:** A sellable SKU with code, name, Category, Unit of Measure, Base Price, optional Ranges, Profile, Attributes, Primary/Alternative Brands, Supplier, and optional Restriction Group. Pack sizes remain separate Products (with an optional parent reference retained for future variant grouping).
* **Base Price:** Standard list price (exclusive of tax) with an `Effective From` date. Historical prices are retained; future-dated Base Prices switch automatically on the server on their `Effective From` date.
* **Unit of Measure (UoM):** *Each* (whole numbers $\ge 1$) or a decimal measure (kg, litre, metre) with a `Minimum` and `Quantity Step`. Changing UoM never alters historical orders.
* **Category Tree:** Hierarchical taxonomy supporting 6+ levels. Branch nodes may hold both subcategories and direct products; full breadcrumbs disambiguate duplicate leaf names.
* **Archive-not-delete:** Any reference entity (Restriction Group, Profile, Attribute, Brand, Supplier) referenced by products or history hides Delete and offers Archive with reference counts.

---

## 2. User Stories

### PM-001: Create a product with the minimum record *(MVP · Must Have)*
* **Story:** As a Head Office User, I want to create a product with code, name, Category, unit, price, and optional Range so that it is live for reps immediately.

```gherkin
Scenario 1: Minimum create
When I create product "SUN-200" ("SPF30 Sun Lotion 200ml") in Category "Suncare" with unit Each and Base Price €12.00
Then the product saves immediately and appears live on the Rep Website Order Pad / Search

Scenario 2: Duplicate code rejected
When I enter a product code that already exists
Then save is blocked with a clear duplicate-code message

Scenario 3: Optional fields deferred
Given I leave Profile, Attributes, Brand, Supplier, and Restriction Group blank
When I save the product
Then it saves cleanly and those sections can be completed later
```

### PM-002: Set and change the Base Price *(MVP: PM-002A / Iter 1: PM-002B · Must Have)*
* **Story:** As a Head Office User, I want to set current and future-dated Base Prices so that pricing updates automatically on the effective date without altering past orders.

```gherkin
Scenario 1: Update current Base Price (PM-002A)
When I change SPF30's Base Price from €12.00 to €12.50 effective today
Then new orders resolve against €12.50 immediately

Scenario 2: Historical prices preserved (PM-002A / PM-002B)
Given an earlier order captured SPF30 at €12.00
When the Base Price changes to €12.50
Then the earlier order retains €12.00 and the product's price history lists both prices

Scenario 3: Future-dated Base Price (PM-002B)
When I schedule a Base Price of €13.00 with Effective From 1 Nov
Then today's orders continue using €12.50 and the server switches automatically to €13.00 on 1 Nov

Scenario 4: Duplicate effective date rejected (PM-002B)
When I enter a second Base Price with the same Effective From date
Then save is rejected with an explanation

Scenario 5: Measure-based price display (PM-002B)
Given a product has unit kg
When I view or edit its Base Price
Then it displays and enters per unit (e.g. "€4.80 per kg")
```

### PM-003: Set Unit of Measure, step and minimum *(Iter 1 · Must Have)*
```gherkin
Scenario 1: Configure decimal measure
When I set unit "kg", Minimum 1.0, Quantity Step 0.5
Then the Rep Website validates quantities in 0.5 kg steps starting at 1.0 kg

Scenario 2: Historical orders unaffected
When I change a product's UoM or step
Then existing Submitted and Accepted orders keep their captured UoM and quantities
```

### PM-004: Maintain Profile, Attributes, Brands, Supplier & Restriction Group *(Iter 1 · Must Have)*
```gherkin
Scenario 1: Primary Brand required before Alternative Brand
When I attempt to add an Alternative Brand without a Primary Brand
Then save is blocked until a Primary Brand is set

Scenario 2: Restriction Group takes effect live
When I assign SPF30 to Restriction Group "Pharmacy-only"
Then SPF30 disappears immediately on the next request for every rep without that Restriction Permission
```

### PM-005: Browse and edit the Category tree *(MVP: PM-005A / Iter 1: PM-005B · Must Have)*
```gherkin
Scenario 1: Counts both ways (PM-005A)
When I open Category "Skincare"
Then it shows "180 products beneath · 12 here", its subcategories, and its direct products under "In Skincare"

Scenario 2: Duplicate leaf disambiguation (PM-005A)
When I search "Accessories"
Then results show full breadcrumbs (e.g. "Health > Haircare > Accessories" vs "Beauty > Nails > Accessories")

Scenario 3: Add subcategory to branch with products (PM-005B)
When I add a subcategory under a node that holds 12 direct products
Then the UI offers an inline "Recategorise products?" prompt

Scenario 4: Rename updates breadcrumbs (PM-005B)
When I rename "Suncare" to "Sun Protection"
Then all breadcrumbs update immediately without altering historical orders or calls
```

### PM-006: Move a category with its subtree *(Iter 1 · Should Have)*
```gherkin
Scenario 1: Impact preview & move
When I move "Suncare" under "Seasonal"
Then I see "4 subcategories and 180 products move" before confirming

Scenario 2: Own subtree blocked
When I attempt to move a category into one of its own descendants
Then the target is rejected
```

### PM-007: Recategorise products in bulk *(Iter 1 · Should Have)*
```gherkin
Scenario 1: Filter -> Review -> Apply
When I filter products in "Skincare", untick 2 exceptions, and move the rest to "Suncare"
Then only the ticked products move to "Suncare"
```

### PM-008: Maintain reference lists with archive-not-delete *(MVP: PM-008A / Iter 1: PM-008B · Must Have)*
```gherkin
Scenario 1: Delete unused vs Archive in-use
Given Brand "SunCo" is referenced by 14 products and Brand "OldCo" is referenced by 0
Then "OldCo" offers Delete with confirmation while "SunCo" hides Delete and offers Archive showing "Used by 14 products"

Scenario 2: Archive Restriction Group warning (PM-008A)
When I archive a Restriction Group with active rep permissions
Then the confirmation warns that existing permissions are kept inactive if the group is later un-archived
```

### PM-009: Archive a category with children *(Iter 1 · Should Have)*
```gherkin
Scenario 1: Guided archive with type-to-confirm
When I archive a category holding subcategories and products
Then I must choose "Move first" or "Archive all" with a product destination and type the category name to confirm
```

### PM-010: Find products (Head Office) *(Iter 1 · Must Have)*
```gherkin
Scenario 1: Multi-facet search
When I search by code, name, brand, supplier, or category-beneath (with optional "Include unavailable and archived-category products")
Then matching products appear with code, breadcrumb, primary brand, live availability state, and current price
```