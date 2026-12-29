# 04 · Coverage Management (Online-First Core)

**Bounded context:** Coverage Management  
**Target releases:** MVP (`CV-001A`, `CV-009`), Iteration 4 (`CV-001B`, `CV-002`, `CV-004`–`CV-008`), Iteration 7 (`CV-003`, `CV-010`)  
**Surfaces:** Manager Website (`M-06`–`M-10`, `M-14`, `M-15`); enforced live on Rep Website (`R`)

---

## 1. Ubiquitous Language & Design Decisions
* **Most-specific wins:** Territory ownership resolves in order: direct Location assignment → Town → County → Region. Every Location has at most one **Primary Rep** (or is **Unassigned**).
* **Append-only Assignment History:** Every ownership change is recorded permanently for audit and Performance attribution.
* **Specialist Assignment:** Attaches a rep to Locations via compound AND/OR scopes (Customer, Location Profile, Brand, Area) without changing Primary Rep. Brand scopes add that brand's products to the Specialist's live Order Pad.
* **Restriction Permission (Live):** Granting or removing a Restriction Group permission takes effect immediately on the rep's next request.

---

## 2. User Stories

### CV-001: Assign a territory or Location to a rep *(MVP: CV-001A / Iter 4: CV-001B · Must Have)*
```gherkin
Scenario 1: Assign with Impact Preview & most-specific wins (CV-001A)
Given Colm holds County Wicklow
When I assign Town Rathdrum (23 Locations) to Aoife
Then Impact Preview shows "23 Locations move from Colm to Aoife"
And on confirm Rathdrum Locations show Effective Owner "Aoife (via Rathdrum)" while other Wicklow Towns remain "Colm (via Wicklow)"

Scenario 2: Rep-anchored Transfer (CV-001B)
When I transfer areas from Colm to Aoife
Then I can expand a County into Towns, Region moves automatically with its last Counties, and adding an already-held area offers Transfer instead of a dead-end
```

### CV-002: See who covers a Location and why *(Iter 4 · Must Have)*
```gherkin
Scenario 1: Effective owner & history
When I open Location Coverage (M-07) for Murphy's Rathdrum
Then I see Effective Owner with source ("Aoife (via Rathdrum)"), any Specialists, and the append-only Assignment History
```

### CV-003: Decide the handover of open visits *(Iter 7 · Must Have)*
```gherkin
Scenario 1: Move vs Leave
Given 9 Locations moving from Colm to Aoife have open Visit Dues
When I confirm the reassignment on M-08
Then I can choose Move (marked "inherited" for Aoife) or Leave (stays on Colm's Rep Website Home immediately as "Handover — finish visit") per visit or Apply-to-all
```

### CV-004: Bulk reassign as a named batch *(Iter 4 · Should Have)*
```gherkin
Scenario 1: Named leave batch
When I filter 23 of Colm's Locations and bulk-reassign them to Aoife as "Paternity cover"
Then direct assignments are created and logged under that named batch
```

### CV-005: Reverse a batch by hand *(Iter 4 · Should Have)*
```gherkin
Scenario 1: Pre-filled reversal
Given batch "Paternity cover" moved 23 Locations Colm -> Aoife and 2 have since been reassigned to Brian
When I choose Reverse on the batch
Then the 21 unchanged Locations are pre-ticked to return to Colm (restoring derived owners) and the 2 changed-since Locations are unchecked and flagged
```

### CV-006: Attach a Specialist to Locations by scope *(Iter 4 · Must Have)*
```gherkin
Scenario 1: Brand scope & live Order Pad
When I create Specialist Assignment "Brian — Brand: SunCo"
Then matching Locations show Brian as Specialist for SunCo and Brian's Order Pad includes SunCo products immediately

Scenario 2: Non-brand compound scope (CV006-D)
Given a Specialist scope has no Brand condition (e.g. Profile "Large pharmacy" AND Area "Wicklow")
When the Specialist opens the Order Pad
Then no extra products are added because of that scope
```

### CV-007: Find and fix Unassigned Locations *(Iter 4 · Must Have)*
```gherkin
Scenario 1: Manager-area-scoped Unassigned list
When I open Unassigned Locations (M-15)
Then I see unassigned shops in my managed area grouped by Town and can assign a single shop or whole Town inline
```

### CV-008: View a rep's coverage and history *(Iter 4 · Should Have)*
```gherkin
Scenario 1: Rep book summary
When I open Colm's coverage summary on M-06
Then I see his territory assignments with carved-out counts ("Wicklow: 140 Locations, 23 carved out"), Specialist scopes, and gained/lost history
```

### CV-009: Grant or remove a Restriction Permission *(MVP · Must Have)*
```gherkin
Scenario 1: Live permission removal
Given Colm holds permission for "Pharmacy-only medicines" and has 2 lines on a Draft Order and 1 submitted Pending Order
When I remove Colm's permission on M-14
Then the confirmation warns "Colm will lose Pharmacy-only medicines immediately. 2 lines already on Draft orders will be flagged as unavailable to him; submitted Pending orders are unaffected."
And on confirm those products vanish from Colm's Order Pad, Search, and Stock Check on his next request
```

### CV-010: See cross-team cover on my reps *(Iter 7 · Should Have)*
```gherkin
Scenario 1: Non-blocking cross-team notice
Given another manager assigns my rep Aoife to cover a visit
Then my Manager Overview (M-01) displays a non-blocking "Covering for another team" notice
```