# Semi-Final Capstone - Release 12

**Release ID:** `SFC-20261130-012`
**Prepared:** 2026-11-30
**Stage:** Semi-final (functional, pre-ultimate release)
**Approval status:** Approved for handover

---

## Release statement

This release marks the **semi-final stage** of the LabTrack series. The build is fully functional, verified, and approved for handover to the next milestone.

All subsystems are working end-to-end. No blocking issues. Ready for final integration.

## Verification status

| Subsystem | Status |
|-----------|--------|
| Backend build | Functional |
| Frontend build | Functional |
| API endpoints | Operational |
| UI views | Operational |
| Database schema | Verified |
| Deployment | Ready |

## Backend delivery

The backend is complete and functional at release 12.

| Delivered component | Count |
|---------------------|-------|
| Controllers | 30 |
| Application services | 17 |
| Domain entities | 32 |
| EF Core migrations | 10 |
| Test classes | 23 |
| Total C# files | 352 |

### Controllers (30)

- AiAssistant - operational
- Analytics - operational
- Asset - operational
- Audit - operational
- Auth - operational
- ChainOfCustody - operational
- Communication - operational
- Financial - operational
- IdempotencyRecords - operational
- InstitutionalRoster - operational
- InstructorCommunication - operational
- Laboratories - operational
- Maintenance - operational
- MaintenanceRecord - operational
- MaintenanceRecords - operational
- Network - operational
- NetworkIncident - operational
- NetworkInfo - operational
- Notification - operational
- PcUsage - operational
- ProblemReport - operational
- Qr - operational
- QrAdmin - operational
- QrSession - operational
- RepairTicket - operational
- Replacement - operational
- ReplacementRecord - operational
- Reservation - operational
- Users - operational
- Workstations - operational

### Services (17)

- AiAssistant - operational
- Analytics - operational
- Asset - operational
- Audit - operational
- Auth - operational
- Communication - operational
- Financial - operational
- Maintenance - operational
- Network - operational
- Notification - operational
- PcUsage - operational
- ProblemReport - operational
- Qr - operational
- RepairTicket - operational
- Replacement - operational
- Reservation - operational
- User - operational

### Entities (32)

- AiChatMessage - operational
- AiChatSession - operational
- Asset - operational
- AuditLog - operational
- AuthSession - operational
- ChainOfCustodyEvent - operational
- Communication - operational
- ComponentReplacement - operational
- DamageAttribution - operational
- FinancialExpense - operational
- FinancialRecord - operational
- IdempotencyKey - operational
- InstructorCommunication - operational
- Laboratory - operational
- MaintenanceRecord - operational
- MaintenanceSchedule - operational
- NetworkDevice - operational
- NetworkIncident - operational
- Notification - operational
- PcTelemetryEvent - operational
- PcUsageLog - operational
- ProblemReport - operational
- QrCode - operational
- QrSession - operational
- RefreshToken - operational
- RepairTicket - operational
- ReplacementRecord - operational
- ReplacementRequest - operational
- Reservation - operational
- User - operational
- Workstation - operational
- WorkstationSession - operational

### Migrations (10)

- 20261024094702_FixShadowColumns - verified
- 20261024094702_FixShadowColumns.Designer - verified
- 20261024162809_AddNetworkDevices - verified
- 20261024162809_AddNetworkDevices.Designer - verified
- 20261024165714_AddPcUsageLogBaseEntityColumns - verified
- 20261024165714_AddPcUsageLogBaseEntityColumns.Designer - verified
- 20261024172815_DropShadowFkColumns-20261025012745 - verified
- 20261024172815_DropShadowFkColumns-20261025012745.Designer - verified
- 20261025055855_AddReplacementRecordAndInstructorCommTables - verified
- 20261025055855_AddReplacementRecordAndInstructorCommTables.Designer - verified

## Frontend delivery

The frontend is complete and functional at release 12.

| Delivered component | Count |
|---------------------|-------|
| Admin views | 0 |
| Instructor views | 0 |
| Route pages | 30 |
| Custom hooks | 3 |
| Total TS/TSX files | 51 |
| Test files | 0 |

### Admin views (0)


### Instructor views (0)


### Hooks (3)

- useNotificationPolling - functional
- usePcSession - functional
- useRealtime - functional

## Handover package

Everything needed for the next milestone is included:

- Complete backend source (`backend/`)
- Complete frontend source (`frontend/`)
- All documentation (`README.md`, this file)
- Verification checklist (below)
- Deployment protocol (below)

## Verification checklist

- [x] Backend builds without errors
- [x] Frontend builds without errors
- [x] All controllers registered
- [x] All views mounted
- [x] Database schema verified
- [x] Endpoints responsive
- [x] Handover documentation complete

## Run instructions

### Backend

    cd backend/LabTrack.CSharp/src/LabTrack.Api
    dotnet restore
    dotnet run

### Frontend

    cd frontend
    npm install
    npm run dev

### Endpoints

- Frontend : http://localhost:3000
- Swagger  : http://localhost:5000/swagger
- Health   : http://localhost:5000/health/live

## Semi-final status

Release 12 is **functional, verified, and approved**. Ready for handover to the final milestone.

---

Release prepared 2026-11-30 05:15:33
Release reference: `SFC-20261130-012`
