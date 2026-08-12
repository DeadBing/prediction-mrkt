using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ResolutionSafetyWorkflow : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "platform_safety_state",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IsStopped = table.Column<bool>(type: "boolean", nullable: false),
                    StopReason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    TriggerMarketId = table.Column<Guid>(type: "uuid", nullable: true),
                    StoppedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RecoveredByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RecoveryReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RecoveredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_platform_safety_state", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "dispute_decisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DisputeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AdminUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_dispute_decisions", x => x.Id);
                    table.CheckConstraint("ck_dispute_decisions_kind", "\"Kind\" IN ('Accept', 'Reject')");
                    table.ForeignKey(
                        name: "FK_dispute_decisions_users_AdminUserId",
                        column: x => x.AdminUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "market_disputes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventId = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ResolutionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubmittedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    ClientRequestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    BondAtoms = table.Column<long>(type: "bigint", nullable: false),
                    BondStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EligibleQuantityAtClose = table.Column<long>(type: "bigint", nullable: false),
                    ExposureAtomsAtClose = table.Column<long>(type: "bigint", nullable: false),
                    EligibilitySnapshotJson = table.Column<string>(type: "jsonb", nullable: false),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ChallengeEndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedByResolutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_market_disputes", x => x.Id);
                    table.CheckConstraint("ck_market_disputes_bond", "\"BondAtoms\" BETWEEN 50000 AND 1000000");
                    table.CheckConstraint("ck_market_disputes_deadline", "\"SubmittedAt\" < \"ChallengeEndsAt\"");
                    table.CheckConstraint("ck_market_disputes_eligibility", "\"EligibleQuantityAtClose\" > 0 AND \"ExposureAtomsAtClose\" > 0");
                    table.CheckConstraint("ck_market_disputes_status", "(\"Status\" = 'PendingReview' AND \"BondStatus\" = 'Reserved' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (\"Status\" = 'Accepted' AND \"BondStatus\" = 'Released' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (\"Status\" = 'Rejected' AND \"BondStatus\" = 'Forfeited' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (\"Status\" = 'Resolved' AND \"BondStatus\" = 'Released' AND \"ResolvedByResolutionId\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_market_disputes_events_EventId",
                        column: x => x.EventId,
                        principalTable: "events",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_market_disputes_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_market_disputes_users_SubmittedByUserId",
                        column: x => x.SubmittedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_market_disputes_wallet_accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "wallet_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "resolution_compensation_payments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CorrectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    TargetEntitlementAtoms = table.Column<long>(type: "bigint", nullable: false),
                    AlreadyCreditedAtoms = table.Column<long>(type: "bigint", nullable: false),
                    PaidAtoms = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_resolution_compensation_payments", x => x.Id);
                    table.CheckConstraint("ck_resolution_compensation_payment", "\"TargetEntitlementAtoms\" >= 0 AND \"AlreadyCreditedAtoms\" >= 0 AND \"PaidAtoms\" > 0 AND \"PaidAtoms\" = GREATEST(\"TargetEntitlementAtoms\" - \"AlreadyCreditedAtoms\", 0)");
                    table.ForeignKey(
                        name: "FK_resolution_compensation_payments_wallet_accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "wallet_accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "resolution_correction_payouts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CorrectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    OutcomeId = table.Column<Guid>(type: "uuid", nullable: false),
                    PayoutAtoms = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_resolution_correction_payouts", x => x.Id);
                    table.CheckConstraint("ck_resolution_correction_payout", "\"PayoutAtoms\" BETWEEN 0 AND 10000");
                    table.ForeignKey(
                        name: "FK_resolution_correction_payouts_outcomes_OutcomeId",
                        column: x => x.OutcomeId,
                        principalTable: "outcomes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "resolution_corrections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    BaselineResolutionId = table.Column<Guid>(type: "uuid", nullable: false),
                    SupersedesCorrectionId = table.Column<Guid>(type: "uuid", nullable: true),
                    IncidentId = table.Column<Guid>(type: "uuid", nullable: false),
                    RevisionNumber = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Method = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    WinningOutcomeId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ProposedByUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ConfirmedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    RejectedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    EvidenceJson = table.Column<string>(type: "jsonb", nullable: false),
                    SourceUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    ProposedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ConfirmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RejectedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AppliedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CompensationAtoms = table.Column<long>(type: "bigint", nullable: false),
                    CompensationJournalId = table.Column<Guid>(type: "uuid", nullable: true),
                    CompensatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_resolution_corrections", x => x.Id);
                    table.CheckConstraint("ck_resolution_corrections_chain", "(\"RevisionNumber\" = 2 AND \"SupersedesCorrectionId\" IS NULL) OR (\"RevisionNumber\" > 2 AND \"SupersedesCorrectionId\" IS NOT NULL)");
                    table.CheckConstraint("ck_resolution_corrections_compensation", "\"CompensationAtoms\" >= 0 AND ((\"CompensatedAt\" IS NULL AND \"CompensationJournalId\" IS NULL AND \"CompensationAtoms\" = 0) OR (\"CompensatedAt\" IS NOT NULL AND ((\"CompensationAtoms\" = 0 AND \"CompensationJournalId\" IS NULL) OR (\"CompensationAtoms\" > 0 AND \"CompensationJournalId\" IS NOT NULL))))");
                    table.CheckConstraint("ck_resolution_corrections_review", "(\"Status\" = 'Proposed' AND \"ConfirmedByUserId\" IS NULL AND \"ConfirmedAt\" IS NULL AND \"RejectedByUserId\" IS NULL AND \"RejectedAt\" IS NULL) OR (\"Status\" = 'Confirmed' AND \"ConfirmedByUserId\" IS NOT NULL AND \"ConfirmedAt\" IS NOT NULL AND \"RejectedByUserId\" IS NULL AND \"RejectedAt\" IS NULL) OR (\"Status\" = 'Rejected' AND \"RejectedByUserId\" IS NOT NULL AND \"RejectedAt\" IS NOT NULL AND \"ConfirmedByUserId\" IS NULL AND \"ConfirmedAt\" IS NULL)");
                    table.CheckConstraint("ck_resolution_corrections_revision", "\"RevisionNumber\" >= 2");
                    table.ForeignKey(
                        name: "FK_resolution_corrections_ledger_journals_CompensationJournalId",
                        column: x => x.CompensationJournalId,
                        principalTable: "ledger_journals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_corrections_market_resolutions_BaselineResolutio~",
                        column: x => x.BaselineResolutionId,
                        principalTable: "market_resolutions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_corrections_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_corrections_outcomes_WinningOutcomeId",
                        column: x => x.WinningOutcomeId,
                        principalTable: "outcomes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_corrections_resolution_corrections_SupersedesCor~",
                        column: x => x.SupersedesCorrectionId,
                        principalTable: "resolution_corrections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_corrections_users_ConfirmedByUserId",
                        column: x => x.ConfirmedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_corrections_users_ProposedByUserId",
                        column: x => x.ProposedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_corrections_users_RejectedByUserId",
                        column: x => x.RejectedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "resolution_incidents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MarketId = table.Column<Guid>(type: "uuid", nullable: false),
                    BaselineResolutionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Trigger = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    TriggerDisputeId = table.Column<Guid>(type: "uuid", nullable: true),
                    ObservedReferenceCandleId = table.Column<Guid>(type: "uuid", nullable: true),
                    Summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OpenedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    OpenedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResolvedByResolutionId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_resolution_incidents", x => x.Id);
                    table.CheckConstraint("ck_resolution_incidents_status", "(\"Status\" = 'Open' AND \"ResolvedByResolutionId\" IS NULL AND \"ResolvedAt\" IS NULL) OR (\"Status\" = 'Resolved' AND \"ResolvedByResolutionId\" IS NOT NULL AND \"ResolvedAt\" IS NOT NULL)");
                    table.CheckConstraint("ck_resolution_incidents_trigger", "(\"Trigger\" = 'AcceptedDispute' AND \"TriggerDisputeId\" IS NOT NULL AND \"ObservedReferenceCandleId\" IS NULL AND \"OpenedByUserId\" IS NOT NULL) OR (\"Trigger\" = 'ProviderCorrection' AND \"TriggerDisputeId\" IS NULL AND \"ObservedReferenceCandleId\" IS NOT NULL AND \"OpenedByUserId\" IS NULL) OR (\"Trigger\" = 'Manual' AND \"TriggerDisputeId\" IS NULL AND \"ObservedReferenceCandleId\" IS NULL AND \"OpenedByUserId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_resolution_incidents_market_disputes_TriggerDisputeId",
                        column: x => x.TriggerDisputeId,
                        principalTable: "market_disputes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_incidents_market_resolutions_BaselineResolutionId",
                        column: x => x.BaselineResolutionId,
                        principalTable: "market_resolutions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_incidents_markets_MarketId",
                        column: x => x.MarketId,
                        principalTable: "markets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_incidents_reference_candles_ObservedReferenceCan~",
                        column: x => x.ObservedReferenceCandleId,
                        principalTable: "reference_candles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_incidents_resolution_corrections_ResolvedByResol~",
                        column: x => x.ResolvedByResolutionId,
                        principalTable: "resolution_corrections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_resolution_incidents_users_OpenedByUserId",
                        column: x => x.OpenedByUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "platform_safety_state",
                columns: new[] { "Id", "IsStopped", "RecoveredAt", "RecoveredByUserId", "RecoveryReason", "StopReason", "StoppedAt", "TriggerMarketId", "UpdatedAt" },
                values: new object[] { new Guid("3f33f3e2-7ac8-48cb-a31b-4642b43307d9"), false, null, null, null, null, null, null, new DateTimeOffset(new DateTime(2026, 8, 12, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)) });

            migrationBuilder.CreateIndex(
                name: "IX_dispute_decisions_AdminUserId",
                table: "dispute_decisions",
                column: "AdminUserId");

            migrationBuilder.CreateIndex(
                name: "IX_dispute_decisions_DisputeId",
                table: "dispute_decisions",
                column: "DisputeId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_market_disputes_AccountId",
                table: "market_disputes",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_market_disputes_EventId_SubmittedByUserId",
                table: "market_disputes",
                columns: new[] { "EventId", "SubmittedByUserId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_market_disputes_MarketId_ResolutionId_Status",
                table: "market_disputes",
                columns: new[] { "MarketId", "ResolutionId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_market_disputes_ResolvedByResolutionId",
                table: "market_disputes",
                column: "ResolvedByResolutionId");

            migrationBuilder.CreateIndex(
                name: "IX_market_disputes_Status_SubmittedAt",
                table: "market_disputes",
                columns: new[] { "Status", "SubmittedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_market_disputes_SubmittedByUserId_ClientRequestId",
                table: "market_disputes",
                columns: new[] { "SubmittedByUserId", "ClientRequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_resolution_compensation_payments_AccountId",
                table: "resolution_compensation_payments",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_compensation_payments_CorrectionId_AccountId",
                table: "resolution_compensation_payments",
                columns: new[] { "CorrectionId", "AccountId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_resolution_correction_payouts_CorrectionId_OutcomeId",
                table: "resolution_correction_payouts",
                columns: new[] { "CorrectionId", "OutcomeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_resolution_correction_payouts_OutcomeId",
                table: "resolution_correction_payouts",
                column: "OutcomeId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_corrections_BaselineResolutionId",
                table: "resolution_corrections",
                column: "BaselineResolutionId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_corrections_CompensationJournalId",
                table: "resolution_corrections",
                column: "CompensationJournalId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_corrections_ConfirmedByUserId",
                table: "resolution_corrections",
                column: "ConfirmedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_corrections_IncidentId_RevisionNumber",
                table: "resolution_corrections",
                columns: new[] { "IncidentId", "RevisionNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_resolution_corrections_MarketId",
                table: "resolution_corrections",
                column: "MarketId",
                unique: true,
                filter: "\"Status\" = 'Proposed'");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_corrections_MarketId_RevisionNumber",
                table: "resolution_corrections",
                columns: new[] { "MarketId", "RevisionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_resolution_corrections_ProposedByUserId",
                table: "resolution_corrections",
                column: "ProposedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_corrections_RejectedByUserId",
                table: "resolution_corrections",
                column: "RejectedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_corrections_SupersedesCorrectionId",
                table: "resolution_corrections",
                column: "SupersedesCorrectionId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_corrections_WinningOutcomeId",
                table: "resolution_corrections",
                column: "WinningOutcomeId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_incidents_BaselineResolutionId",
                table: "resolution_incidents",
                column: "BaselineResolutionId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_incidents_MarketId_BaselineResolutionId_Status",
                table: "resolution_incidents",
                columns: new[] { "MarketId", "BaselineResolutionId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_resolution_incidents_ObservedReferenceCandleId",
                table: "resolution_incidents",
                column: "ObservedReferenceCandleId",
                unique: true,
                filter: "\"ObservedReferenceCandleId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_incidents_OpenedByUserId",
                table: "resolution_incidents",
                column: "OpenedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_incidents_ResolvedByResolutionId",
                table: "resolution_incidents",
                column: "ResolvedByResolutionId");

            migrationBuilder.CreateIndex(
                name: "IX_resolution_incidents_Status_OpenedAt",
                table: "resolution_incidents",
                columns: new[] { "Status", "OpenedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_resolution_incidents_TriggerDisputeId",
                table: "resolution_incidents",
                column: "TriggerDisputeId",
                unique: true,
                filter: "\"TriggerDisputeId\" IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_dispute_decisions_market_disputes_DisputeId",
                table: "dispute_decisions",
                column: "DisputeId",
                principalTable: "market_disputes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_market_disputes_resolution_corrections_ResolvedByResolution~",
                table: "market_disputes",
                column: "ResolvedByResolutionId",
                principalTable: "resolution_corrections",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_resolution_compensation_payments_resolution_corrections_Cor~",
                table: "resolution_compensation_payments",
                column: "CorrectionId",
                principalTable: "resolution_corrections",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_resolution_correction_payouts_resolution_corrections_Correc~",
                table: "resolution_correction_payouts",
                column: "CorrectionId",
                principalTable: "resolution_corrections",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_resolution_corrections_resolution_incidents_IncidentId",
                table: "resolution_corrections",
                column: "IncidentId",
                principalTable: "resolution_incidents",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_resolution_incidents_market_disputes_TriggerDisputeId",
                table: "resolution_incidents");

            migrationBuilder.DropForeignKey(
                name: "FK_resolution_incidents_resolution_corrections_ResolvedByResol~",
                table: "resolution_incidents");

            migrationBuilder.DropTable(
                name: "dispute_decisions");

            migrationBuilder.DropTable(
                name: "platform_safety_state");

            migrationBuilder.DropTable(
                name: "resolution_compensation_payments");

            migrationBuilder.DropTable(
                name: "resolution_correction_payouts");

            migrationBuilder.DropTable(
                name: "market_disputes");

            migrationBuilder.DropTable(
                name: "resolution_corrections");

            migrationBuilder.DropTable(
                name: "resolution_incidents");
        }
    }
}
