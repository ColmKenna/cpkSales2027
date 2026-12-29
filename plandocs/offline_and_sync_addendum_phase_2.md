# Standalone Addendum: Offline & Sync (Tablet Channel)

**Status:** Extracted Additive Specification (Phase 2 — Native / Offline Tablet App)  
**Bounded context:** Sales Operations (offline field client), Identity & Access (tablet sessions), and Visit Planning (offline conflicts)  
**Primary users:** Field Salesperson (tablet); Sales Manager (conflict visibility)  
**Additive screens:** `T-01` Sync & Unsent Items, `M-05` Schedule Conflicts (manager view), plus offline-only state overlays on Rep Home (`T-02`), Location (`T-05`), Order Entry (`T-07`), and Sent Item View (`T-08`).

---

## 1. Architectural Seam & Ubiquitous Language

* **Shared server contract:** Tablet submits Calls, Stock Checks, Orders, Leads, Prospects, Range Proposals, and schedule changes to the exact same idempotent domain endpoints used by the online Rep Website, carrying a client-generated idempotency key and the **Snapshot ID**.
* **Valid when captured (`BR-NEW-006`):** Uploaded items validate against the snapshot in force when captured; later availability, reassignment, or permission changes never reject uploads.
* **Strict storage separation (`T-4.1.1`):** Local `Unsent` work is stored separately from the `Morning Snapshot` so downloading a fresh snapshot, signing out, or refreshing an expired session can never overwrite or erase rep work.
* **Unsent lifecycle:** `In Progress` (survives Syncs) → `Ready to Send` (queued for upload) → `Sent` (confirmed by server, read-only on device). Technical upload faults move to `Needs Attention`.
* **`"As of [date] sync"` (`BR-NEW-007`):** Shown on the tablet *only* when the last Sync occurred before today. Never used on the online Rep Website or Customer Self-Service.
* **24-hour offline session window:** Measured from the last successful connected sign-in.
* **Background invitation exception (`C1.5`, `C1.7`):** Customer re-invitation requests and rep approvals exchange in the background whenever signal is present.

---

## 2. User Stories

### OS-001: Sync my tablet
* **Legacy ID:** Area 1 US-001 | **Priority:** Must Have (Phase 2)
* **Acceptance Criteria:**
  1. Upload-first manual Sync (`"Sending 2 of 3"`), individual server confirmation, leaves `In Progress` untouched, always downloads fresh `Morning Snapshot`.
  2. Connection lost mid-upload preserves confirmed items as `Sent` and remaining items as unsent without duplication on retry.
  3. No signal shows `"No connection — your work is saved on this tablet"`.
  4. Expired session blocks upload and shows `"Sign in again to send N items"`.
  5. Business changes after capture never reject upload (`BR-NEW-006`).
  6. Snapshot download never modifies or deletes `Unsent` items.

### OS-002: Be reminded to Sync
* **Legacy ID:** Area 1 US-002 | **Priority:** Should Have (Phase 2)
* **Acceptance Criteria:**
  1. Primary reminder on last scheduled visit saved with Unsent items.
  2. Primary reminder on signal return (max 1/hr cap).
  3. Primary reminder on new work captured after last visit (max 1/hr cap).
  4. Soft late-day Home counter highlight at configured head-office hour.
  5. Quiet when 0 Unsent items exist or before morning Sync.

### OS-003: Resolve items in Needs Attention
* **Legacy ID:** Area 1 US-017 | **Priority:** Must Have (Phase 2)
* **Acceptance Criteria:**
  1. Business changes never land here (`BR-NEW-006`).
  2. Technical faults listed at top of `T-01` with `Open` and `Delete`.
  3. `Mark ready to send` requeues an Order for next Sync.
  4. Unaccepted Calls in `Needs Attention` may be deleted after confirmation.
  5. Included in Home Unsent count and reminders.

### OS-004: Offline item states, staleness hedging, and website handoff
* **Legacy ID:** Area 1 overlays | **Priority:** Must Have (Phase 2)
* **Acceptance Criteria:**
  1. Local Order lifecycle `In Progress` → `Ready to Send` → `Sent` (read-only after Sync).
  2. Unsynced Calls allow in-place `Edit Call`; `Sent` Calls replace it with `Open on website` and `Record follow-up call`.
  3. `Open on website` disabled offline (`"Needs a connection"`).
  4. `"As of [date] sync"` shown only when last Sync was before today.
  5. Contextual post-snapshot notices on Unsent work for Unavailable products, removed permissions, and reassigned Locations.

### OS-005: Sign in on the tablet and return to my downloaded day offline
* **Legacy ID:** Staff & Tablet Sign-in US-003 | **Priority:** Must Have (Phase 2)
* **Acceptance Criteria:**
  1. Connected first entry downloads initial snapshot.
  2. Offline return within 24 hours opens Home directly from stored snapshot.
  3. No previous snapshot requires connected sign-in first.
  4. Elapsed 24-hour window prompts connected re-auth while preserving Unsent work.
  5. Reduced permissions enforce immediately on new work after next Sync.

### OS-006: Sign in again when tablet Sync requires it
* **Legacy ID:** Staff & Tablet Sign-in US-004 | **Priority:** Must Have (Phase 2)
* **Acceptance Criteria:**
  1. Expired session at Sync preserves all Unsent items and prompts `"Sign in again to send N items"`.
  2. Connected sign-in automatically resumes interrupted Sync.
  3. No signal explains connection is needed.
  4. Offline expiry within 24h window allows continued capture until back in range.

### OS-007: Sign out of the tablet without losing saved work
* **Legacy ID:** Staff & Tablet Sign-in US-005 | **Priority:** Must Have (Phase 2)
* **Acceptance Criteria:**
  1. Manual sign-out warns when Unsent items exist.
  2. Manual and automatic logouts retain all Unsent items on device.
  3. Retained Unsent work is isolated to the capturing rep.

### OS-008: See and clear an offline Schedule Conflict
* **Legacy ID:** Visit Planning US-014 | **Priority:** Should Have (Phase 2)
* **Acceptance Criteria:**
  1. Raised at Sync when manager cover/cancel/window move overtakes offline move; manager version applies meanwhile.
  2. `Suggested Day` changes never raise conflicts.
  3. Either party amending clears conflict from `Open` with no Resolve button.
  4. Manager `M-05` shows `Open` (earliest-first) and `Resolved` (audit history).

### OS-009: Cross-domain offline overlays
* **Priority:** Should Have (Phase 2)
* **Acceptance Criteria:**
  1. On-device Best Price Wins, Break Prompts, Offer Summary, Overrides/FOC, and Review guardrails from snapshot; whole-day promotion periods.
  2. Offline Multi-Branch persistence + handoff to desktop grid on Sync.
  3. Offline Leads/Prospects/GPS queue (`"not yet sent"`); Duplicate Match runs on Sync.
  4. Run-out offline oversell uploads under valid-when-captured; negative `Remaining` routed to Head Office.
  5. Background invite sync exception (`C1.5`/`C1.7`).

---

## 3. Phase 2 Open Questions & Technical Spikes
1. Snapshot size & local search performance spike (500+ Locations, 250+ SKUs, pricing/promotion rules).
2. Disabled rep account with Unsent work (blocks `OS-005`).
3. Default late-day soft reminder hour (`OS-002`).
4. Mid-flight live promotion edits (`OS-009`).