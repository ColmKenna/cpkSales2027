# Field Sales Management System — Online-First Modular Spec Pack Index

**Version:** Online-First Core (Phase 1: MVP through Iteration 13) + Phase 2 Offline Tablet Addendum  
**Purpose:** Master index, reading order, global online-first rules, and file-to-iteration map for engineering, QA, and UX teams building the platform.

---

## 1. Global Online-First Rules (Apply Across All Core Specs)

1. **Live server truth by default:** Prices, promotions, availability states, Run-out `Remaining`, order statuses, permissions, and coverage changes take effect immediately on save or next request. No `"as of sync"` hedging or `"Open on website"` handoffs exist on online surfaces.
2. **One unified Rep Website:** Field execution, planning, corrections, prospecting, chain ordering, and performance live in one responsive web application (`R-01`–`R-16`) supporting desktop, laptop, tablet browser, and phone browser.
3. **Unified order lifecycle:** Orders move `Draft` → `Pending` (editable/cancellable in place by the Capturing Rep until daily cut-off) → `Accepted` (automatic at cut-off, read-only; `Accepted, partly despatched` as warehouse despatches are recorded), or `Held` / `Rejected` / `Cancelled`.
4. **Shared Phase 2 seam (`Valid when captured`):** Every submitted Call, Stock Check, Order, Lead, Prospect, and Schedule Move uses an idempotent domain command and freezes capture-time values (`BR-NEW-006`). Online, capture time and submit time are the same instant; Phase 2 offline tablets submit against the exact same API with their capture timestamp.
5. **Security & compliance:** Role-based access is checked server-side on every read/write (`ST-002`). Restricted Products are completely absent from all views, searches, and API responses for users without the matching Restriction Permission (`A1-017`, `CV-009`).

---

## 2. Spec Pack Reading Order & File Map

| File | Bounded Context | Target Releases | Status |
| :--- | :--- | :--- | :--- |
| **`00-online-first-spec-pack-index.md`** | Master Index & Global Rules | All | Ready |
| **`online-first-mvp-iterative-roadmap.md`** | Lossless MVP + 14-Iteration Roadmap | MVP – Iter 14 | Ready |
| **`screen-inventory-ux-brief-online-first.md`** | Global UX Patterns, Screens & Flows | MVP – Iter 14 | Ready |
| **`01-staff-sign-in-online.md`** | Identity & Access (`ST-001`–`ST-002`) | **MVP** | Ready |
| **`02-product-management-online.md`** | Product Catalogue (`PM-001`–`PM-010`) | **MVP**, Iter 1 | Ready |
| **`03-customer-directory-online.md`** | Customer Directory (`CD-001`–`CD-011`) | **MVP**, Iter 3 | Ready |
| **`04-coverage-management-online.md`** | Coverage Management (`CV-001`–`CV-010`) | **MVP**, Iter 4, 7 | Ready |
| **`05-head-office-order-processing-online.md`** | Ordering — Head Office (`HO-002`, `HO-004`–`HO-008`) | **MVP**, Iter 2, 9–13 | Ready |
| **`rep-at-a-location-online-core.md`** | Area 1: Field Visit Core (`A1-001`–`A1-020`) | **MVP**, Iter 1–3, 5–10, 13 | Ready |
| **`06-range-lifecycle-online.md`** | Range Lifecycle (`RL-001`–`RL-011`) | Iter 2 | Batch 2 |
| **`07-pricing-online.md`** | Pricing (`PR-001`–`PR-009`) | Iter 5 | Batch 2 |
| **`08-promotions-online.md`** | Promotions (`PO-001`–`PO-008`) | Iter 6 | Batch 2 |
| **`09-visit-planning-online.md`** | Visit Planning (`VP-001`–`VP-016`) | Iter 7, 8 | Batch 3 |
| **`10-master-branch-ordering-online.md`** | Master & Branch Ordering (`MB-001`–`MB-008`) | Iter 9 | Batch 3 |
| **`11-prospecting-and-leads-online.md`** | Prospecting & Leads (`PL-001`–`PL-007`) | Iter 10 | Batch 3 |
| **`12-stock-allocation-online.md`** | Stock Allocation (`SA-001`–`SA-005`) | Iter 11 | Batch 4 |
| **`13-targets-and-performance-online.md`** | Targets & Performance (`TP-001`–`TP-007`) | Iter 12 | Batch 4 |
| **`14-self-service-online.md`** | Customer Self-Service (`SS-001`–`SS-009`) | Iter 13 | Batch 4 |
| **`offline-and-sync-addendum.md`** | Phase 2 Offline Tablet & Sync (`OS-001`–`OS-009`) | Iter 14 (Phase 2) | Ready |