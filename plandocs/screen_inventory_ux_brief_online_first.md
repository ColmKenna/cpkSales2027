# Field Sales Management System — Screen Inventory & UI Brief (Online-First Core)

**Status:** Refactored for Online-First Core + Phase 2 Offline Tablet Addendum  
**Derived from:** `rep-at-a-location-online-core.md`, `offline-and-sync-addendum.md`, `online-first-mvp-iterative-roadmap.md`

## Surfaces
| Prefix | Surface | Device | Connectivity | Phase |
| :--- | :--- | :--- | :--- | :--- |
| **R** | Rep website (unified) | Desktop, laptop, tablet browser, phone browser | **Online-first (live)** | Phase 1 (MVP+) |
| **M** | Manager website | Desktop / laptop | Online | Phase 1 (MVP+) |
| **H** | Head office website | Desktop / laptop | Online | Phase 1 (MVP+) |
| **C** | Customer self-service | Web + online-only app | Online | Phase 1 (Iter 13) |
| **T** | Native offline tablet overlays | iOS / Android / Windows tablet | **Offline-capable** | Phase 2 (Iter 14) |

## Core Principles
1. **Live server truth by default:** No `"as of sync"` hedging or `"Open on website"` handoffs on online screens.
2. **Routine orders auto-accept at cut-off:** `Draft` → `Pending` (editable by Capturing Rep until cut-off) → `Accepted` (read-only). People decide only Range Proposals, Duplicate Matches, Account Approvals, Stock Allocation, and pre-cut-off Holds/Rejects.
3. **Performance is measured per Location:** Never rolled up to the Customer as a whole.

## Unified Rep Website (`R`)
* **R-01 Home (Today & Exceptions)** *(legacy T-02)*
* **R-02 Location Search** *(legacy T-04)*
* **R-03 Location Hub** *(legacy T-05)*
* **R-04 Call & Stock Check / Stock Mentioned** *(legacy T-06 + R-04 Call correction)*
* **R-05 Order Entry — Order Pad, Low Tab, Search All & Review** *(legacy T-07)*
* **R-06 Submitted Order & Call Detail** *(legacy T-08 + R-04 Pending edit)*
* **R-07 Week Agenda (Quick Moves)** *(legacy T-03)*
* **R-08 Planner (Weekly Calendar & Map)** *(legacy R-01)*
* **R-09 Cycle End Digest** *(legacy R-02)*
* **R-10 Rep Performance** *(legacy R-03)*
* **R-11 My Leads & Lead Capture** *(legacy T-09)*
* **R-12 Create / Complete Prospect** *(legacy T-10)*
* **R-13 Master Location View** *(legacy T-11)*
* **R-14 Range Review** *(section within R-04; legacy T-12)*
* **R-15 Multi-Branch Order** *(adaptive; legacy M-11 + T-13)*
* **R-16 Split Review** *(legacy T-14)*

## Manager (`M`), Head Office (`H`), Customer (`C`) & Phase 2 Tablet (`T`)
* **Manager (`M-01`–`M-17`):** Visit Overview, Absences, Campaigns, Territories, Coverage, Bulk Reassign, Specialists, Targets, Performance, Rep Permissions, Unassigned, One-off Visit Due, Online Ordering Approvals (`M-17`), and Phase 2 Schedule Conflicts (`M-05`).
* **Head Office (`H-01`–`H-31`):** Worklist (`H-01`), Order Detail (`H-02`), Despatch (`H-03`), Range Proposal (`H-04`), Duplicate Review (`H-05`), Held Orders (`H-06`), Order List (`H-31`), Short Products & Allocation (`H-08`–`H-11`), Catalogue/Ranges/Pricing/Promotions/Directory (`H-12`–`H-30`).
* **Customer (`C-01`–`C-09`):** Invite/Sign-in, My Locations, Usual Products (`C-09`), Curated Catalogue & Search, Single-Location Order, Multi-Branch Grid (`C-05`), History & Repeat, Staff Account Creation (`C-08`).
* **Phase 2 Tablet Overlays (`T-01`):** Manual upload-first Sync, `Unsent` / `Needs Attention`, `"as of [date] sync"` hedging, `"Open on website"`, 24h offline session window.

## Suggested Design Order
1. `R-05` Order Entry & the Order Line
2. `R-04` Call & Stock Check / Stock Mentioned
3. `R-01` Home, `R-02` Search & `R-03` Location Hub
4. `H-01` Worklist, `H-02` Order Detail & `H-03` Despatch Recording
5. `R-08` Planner
6. `H-10` Allocation & `H-16` Category Archive
7. Remaining online admin (`H-*`, `M-*`), Chain Ordering (`R-13`–`R-16`), and Customer Self-Service (`C-*`)
8. Phase 2 Offline Tablet (`T-01`, `M-05` & offline overlays)