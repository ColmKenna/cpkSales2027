# Online-First Field Sales Platform — Lossless MVP & Iterative Roadmap

**Scope:** Complete `field-sales` product backlog across all 15 bounded-context areas (152 original stories → 135 unsplit + 35 split children + 3 superseded = 170 deliverable units, 0 dropped).  
**Primary Channel:** Responsive online Rep Website + Head Office + Manager + Customer Self-Service (Iter 13) + Native Offline Tablet App (Iter 14).

## Release & Iteration Summary

| Release | Theme | Units | Key Story / Child IDs |
| :--- | :--- | :---: | :--- |
| **MVP** | Online Field Sales Core & Auto-Cut-off Fulfilment | 24 | `ST-001`, `ST-002`, `CD-007A`, `CD-001`, `CD-003A`, `PM-005A`, `PM-001`, `PM-002A`, `PM-008A`, `CV-001A`, `CV-009`, `A1-001A`, `A1-002A`, `A1-005A`, `A1-006`, `A1-007A`, `A1-011A`, `A1-012`, `A1-013A`, `A1-014`, `A1-015`, `A1-017`, `HO-008A`, `HO-004` |
| **Iter 1** | Full Catalogue Admin & Competitor Notes | 11 | `PM-002B`, `PM-003`, `PM-004`, `PM-005B`, `PM-006`, `PM-007`, `PM-008B`, `PM-009`, `PM-010`, `A1-007B`, `A1-016` |
| **Iter 2** | Seasonal Ranges, Availability & Replacements | 17 | `RL-001`–`RL-008`, `RL-008b`, `RL-009`–`RL-011`, `A1-009`, `A1-010`, `HO-008B`, `A1-001B`, `A1-013B` |
| **Iter 3** | Customer Directory, Profiles, GPS & Closures | 12 | `CD-006`, `CD-002`, `CD-003B`, `CD-004`, `CD-005`, `CD-007B`, `CD-008`, `CD-009`, `CD-010`, `CD-011`, `A1-002B`, `A1-008` |
| **Iter 4** | Territory Coverage, Bulk Reassign & Specialists | 7 | `CV-001B`, `CV-002`, `CV-004`, `CV-005`, `CV-006`, `CV-007`, `CV-008` |
| **Iter 5** | Commercial Pricing, Tiers, Breaks & Discretion | 11 | `PR-001`–`PR-007`, `PR-009`, `A1-007C`, `A1-011B`, `A1-013C` *(supersedes `PR-008`)* |
| **Iter 6** | Automated Promotions & Offer Intelligence | 9 | `PO-001`–`PO-008`, `A1-011C` |
| **Iter 7** | Visit Planning, Cycles, Absences & Handovers | 14 | `VP-001`–`VP-009`, `CV-003`, `CV-010`, `A1-001C`, `A1-003`, `A1-004` |
| **Iter 8** | Manager Visit Overview, One-offs & Campaigns | 7 | `VP-010`–`VP-013`, `A1-005B`, `VP-015`, `VP-016` |
| **Iter 9** | Master & Branch Ordering (Chains & Agreed Ranges) | 10 | `MB-001`–`MB-008`, `HO-005`, `A1-020` |
| **Iter 10** | Prospecting, Leads & Duplicate Resolution | 10 | `PL-001`–`PL-007`, `HO-005b`, `A1-018`, `A1-019` |
| **Iter 11** | Head Office Order Controls & Stock Allocation | 9 | `HO-007`, `HO-002A`, `HO-006`, `HO-008C`, `SA-001`–`SA-005` *(supersedes `HO-001`, `HO-003`)* |
| **Iter 12** | Targets, Attribution & Sales Performance | 8 | `TP-001`–`TP-007`, `HO-002B` |
| **Iter 13** | Customer Self-Service Ordering (Web & Online App) | 12 | `SS-001`–`SS-009`, `HO-006b`, `A1-001D`, `A1-002C` |
| **Iter 14** | Native Offline Tablet App & Sync Layer (Phase 2) | 9 | `OS-001`–`OS-009` |

## Why This Sequencing Works
* **MVP first:** Delivers the smallest usable online end-to-end loop (sign-in → geography/customers/products/restrictions → live Location search → Call & Suggested-List Stock Check → Order Pad → Draft/Pending edit → automatic cut-off acceptance → warehouse despatch).
* **Online-only Self-Service (Iter 13) before Offline Tablet (Iter 14):** Self-Service reuses live server APIs with zero client-side engine duplication; deferring the tablet app prevents rewriting the Morning Snapshot schema and on-device pricing engine during Iterations 5–13.
* **Offline-ready backend seam from MVP:** Idempotent domain commands and capture-time order snapshots (`Valid when captured`, `BR-NEW-006`) allow Iteration 14 to plug in without schema rewrites.