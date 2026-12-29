# 01 · Staff Sign-in (Online-First Core)

**Bounded context:** Identity & Access  
**Target release:** MVP  
**Surfaces:** Rep Website (`R`), Manager Website (`M`), Head Office Website (`H`)  
**Phase 2 Offline Reference:** Tablet 24-hour offline sign-in, expired-session Sync recovery, and offline logout retention (`US-003`–`US-005`) are extracted to `offline-and-sync-addendum.md` (`OS-005`–`OS-007`).

---

## 1. Scope & Assumptions
* **In scope:** Online sign-in for Field Salesperson, Sales Manager, and Head Office User roles; role-based area routing; server-side authorization on every read and action; immediate online role removal; online sign-out.
* **Out of scope:** Customer self-service invitations and sign-in (`SS-001`–`SS-002`); staff account provisioning, identity provider selection, MFA, and admin-role design (`MI-03`).
* **Assumptions:** Staff identities and role assignments exist prior to sign-in. One sign-in session covers all staff roles held by a Staff Member.

---

## 2. User Stories

### ST-001 (legacy US-001): Sign in to the staff website
* **Priority:** Must Have (MVP) | **Status:** Ready
* **Story:** As a Staff Member, I want to sign in to the staff website so that I am routed to the area permitted by my role.

**Acceptance Criteria:**
```gherkin
Scenario 1: Single-role sign-in (Field Salesperson)
Given Colm holds only the Field Salesperson role
When Colm signs in with valid credentials
Then Colm lands on Rep Website Home (R-01)

Scenario 2: Single-role sign-in (Sales Manager)
Given Fiona holds only the Sales Manager role
When Fiona signs in with valid credentials
Then Fiona lands on Manager Visit Planning Overview (M-01)

Scenario 3: Single-role sign-in (Head Office User)
Given Niamh holds only the Head Office User role
When Niamh signs in with valid credentials
Then Niamh lands on Head Office Worklist (H-01)

Scenario 4: Multi-role sign-in
Given a Staff Member holds both Sales Manager and Head Office User roles
When they sign in with valid credentials
Then they can switch between Manager and Head Office areas without signing in again

Scenario 5: Invalid credentials
When a user submits an invalid email or password
Then sign-in is rejected with a generic error message without revealing which field was wrong

Scenario 6: Disabled staff account
Given a Staff Member's account is disabled
When they attempt to sign in
Then access is denied and no staff data is exposed

Scenario 7: Expired online session
Given Colm's online session has expired
When Colm navigates or submits an action
Then Colm is redirected to sign-in and returned to his intended page after re-authenticating

Scenario 8: Online sign-out
When Colm chooses Sign out on the staff website
Then his session ends immediately and protected pages require signing in again
```

---

### ST-002 (legacy US-002): Enter only staff areas allowed by my role
* **Priority:** Must Have (MVP) | **Status:** Ready | **Dependencies:** `ST-001`
* **Story:** As a Field Salesperson, I want the website to enforce my permitted area so that I cannot enter a manager or head-office function by mistake.

**Acceptance Criteria:**
```gherkin
Scenario 1: Permitted rep link
Given Colm is signed in as a Field Salesperson
When Colm follows a link to the rep website
Then the rep page opens

Scenario 2: Denied direct URL
Given Colm is signed in as a Field Salesperson
When Colm navigates directly to a Head Office URL (e.g. /head-office/worklist)
Then access is denied with a clear message and zero Head Office data is returned

Scenario 3: Immediate online role removal
Given Fiona holds the Sales Manager role in an open browser session
When Fiona's Sales Manager role is removed
Then her next read or write request to any Manager endpoint is rejected immediately
```

**Non-functional notes:**
* Access checks apply server-side to every API read and write, never solely by hiding navigation links.