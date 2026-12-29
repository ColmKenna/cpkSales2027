# 03 · Customer Directory (Online-First Core)

**Bounded context:** Customer Directory  
**Target releases:** MVP (`CD-001`, `CD-003A`, `CD-007A`) & Iteration 3 (`CD-002`, `CD-003B`, `CD-004`, `CD-005`, `CD-006`, `CD-007B`, `CD-008`, `CD-009`, `CD-010`, `CD-011`)  
**Surfaces:** Head Office Website (`H-25`–`H-30`); field GPS & temporary closures on Rep Website (`R-03`)

---

## 1. Ubiquitous Language & Design Decisions
* **Customer vs. Location:** A Customer is the buying organisation; a **Location** is a physical shop belonging to a Customer (the unit of performance measurement).
* **Location Profile (multi-profile resolution, `BR-NEW-005`):** A Location may hold multiple Location Profiles. Where multiple profiles supply defaults for Visit Frequency, Visit Duration, or per-product Low Stock Thresholds, each field resolves independently to the **most demanding value** (most frequent visits, longest duration, highest threshold). Per-Location overrides beat all profiles.
* **Main Contact:** Exactly one Active Contact per Location. Marking a Main Contact Inactive flags the Location `"Replacement Needed"`.
* **GPS Capture (Live):** Rep taps `"Set location from GPS"` on `R-03 Location Hub`; saves immediately with Precision `"Confirmed on site"` (confirming first if $>2\text{ km}$ from expected).
* **Temporarily Closed vs. Closed:** Temporarily Closed blocks visit scheduling inside the window (orders unaffected) and can be extended/shortened live by Head Office or the rep. Permanently Closed cancels open visits, blocks new Calls/Orders, keeps history searchable, and leaves submitted Pending Orders intact.

---

## 2. User Stories

### CD-001: Create a Customer with its Locations *(MVP · Must Have)*
```gherkin
Scenario 1: Create Customer and Location
When I create Customer "Murphy Group" and add Location "Murphy's Pharmacy" in Town "Rathdrum"
Then the Location is saved and available for territory assignment immediately
```

### CD-002: Set Location's Type, Profile & Master Location *(Iter 3 · Must Have)*
```gherkin
Scenario 1: Multiple Location Profiles
Given Location "Murphy's Rathdrum" holds "Large pharmacy" (every 2 weeks, threshold 6) and "Rural" (every 4 weeks, threshold 3)
Then resolved defaults show "Every 2 weeks (from Large pharmacy)" and Low Stock Threshold 6

Scenario 2: Same-Customer Master Location
When I link a Location to a Master Location belonging to the same Customer
Then the link saves; attempting to link a Master Location from a different Customer is rejected
```

### CD-003: Manage Contacts and their Location links *(MVP: CD-003A / Iter 3: CD-003B · Must Have)*
```gherkin
Scenario 1: Single Main Contact enforcement (CD-003A)
Given Mary Walsh is Main Contact at Rathdrum
When I set John Byrne as Main Contact
Then the UI prompts "Replace Mary Walsh as main contact?" and updates on confirm

Scenario 2: Multi-Location Contact (CD-003A)
When I link one Contact to 3 Locations
Then the Contact appears on all 3 Location records

Scenario 3: Hide Inactive Contacts (CD-003B)
Given a Location has 2 Active and 3 Inactive Contacts
Then only the 2 Active Contacts show by default with a "Show inactive (3)" toggle
```

### CD-004: Replace or retire a Main Contact *(Iter 3 · Must Have)*
```gherkin
Scenario 1: Mark Main Contact Inactive
When I mark Mary Walsh Inactive without naming a replacement
Then Rathdrum is flagged "Mary Walsh (inactive) — replacement needed" live on R-03 and in Gap Lists (H-30)
```

### CD-005: Capture a Location's position from the field *(Iter 3 · Should Have)*
```gherkin
Scenario 1: Live GPS capture
When a rep at Rathdrum taps "Set location from GPS" on R-03
Then coordinates save immediately with Precision "Confirmed on site" and previous coordinates are retained for revert

Scenario 2: Far reading confirmation
Given the device reading is more than 2 km from the expected Town/Eircode position
When the rep taps "Set location from GPS"
Then the UI asks the rep to confirm before saving
```

### CD-006: Maintain Location Profiles and defaults *(Iter 3 · Must Have)*
```gherkin
Scenario 1: Profile defaults & impact
When I update Visit Frequency or a product's Low Stock Threshold on "Large pharmacy"
Then I see how many Locations are affected before saving, and resolved defaults update live
```

### CD-007: Maintain geography and move a Town *(MVP: CD-007A / Iter 3: CD-007B · Must Have)*
```gherkin
Scenario 1: Maintain hierarchy (CD-007A)
When I create Region "Leinster", County "Wicklow", and Town "Rathdrum"
Then Town belongs strictly to County and County to Region

Scenario 2: Move Town with territory impact (CD-007B)
When I move Town "Arklow" from Wicklow to Wexford
Then I see "23 locations move to Wexford; Primary Rep changes from Colm to Brian" before confirming

Scenario 3: Archive Town in use (CD-007B)
Given a Town has Locations
Then Delete is hidden and Archive hides the Town from new Locations while preserving existing ones
```

### CD-008: Work the gap lists *(Iter 3 · Should Have)*
```gherkin
Scenario 1: Inline fixable gaps
When I open Gap Lists (H-30) filtered by "Inactive Main Contact", "No Profile", "No Rep", or "Unconfirmed Position"
Then I can fix each gap inline without leaving the list
```

### CD-009: Maintain Location Type & Contact Type lists *(Iter 3 · Should Have)*
```gherkin
Scenario 1: Archive-not-delete
When I manage Location Types or Contact Types
Then referenced types hide Delete and offer Archive
```

### CD-010: Record a temporary closure *(Iter 3 · Must Have)*
```gherkin
Scenario 1: Live temporary closure & rep extension
When Head Office or the rep records or extends a Temporary Closure on R-03 ("Closed until 14 Oct")
Then visit scheduling is blocked inside that window immediately while Orders remain unaffected
```

### CD-011: Close or reopen a Location *(Iter 3 · Must Have)*
```gherkin
Scenario 1: Permanent Close
When I permanently Close Rathdrum
Then open Visit Dues are Cancelled (not Missed), new Calls/Orders are blocked, existing Draft Orders cannot be submitted, and submitted Pending Orders continue normally

Scenario 2: Reopen
When I Reopen a Closed Location
Then it becomes active again and resumes recurring scheduling from the next Cycle Period
```