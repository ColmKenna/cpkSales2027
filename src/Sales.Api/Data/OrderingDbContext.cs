using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Sales.Api.Features.Catalog;
using Sales.Api.Features.Coverage;
using Sales.Api.Features.Directory;
using Sales.Api.Features.Orders;
using Sales.Api.Features.Pricing;
using Sales.Api.Features.Prospecting;
using Sales.Api.Features.SelfService;
using Sales.Api.Features.StockAllocation;
using Sales.Api.Features.Tablet;
using Sales.Api.Features.Targets;
using Sales.Api.Features.Visits;

namespace Sales.Api.Data;

/// <summary>
///     The sample API's database. An order copies the item's name and price and holds its id without a
///     foreign key, so the Catalog and Orders features can later move to separate databases.
/// </summary>
internal sealed class OrderingDbContext(DbContextOptions<OrderingDbContext> options) : DbContext(options)
{
    // SQL Server compares text without regard to case by default. Subject ids are case-sensitive, so
    // one customer could otherwise read another's orders. SKUs are stored in upper case and use the
    // same collation so that their sort order matches the catalog cursor.
    private const string CaseSensitiveCollation = "Latin1_General_100_BIN2";

    // The database keeps the time without an offset, and it is always UTC.
    private static readonly ValueConverter<DateTimeOffset, DateTime> UtcDateTime = new(
        value => value.UtcDateTime,
        value => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)));

    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();
    public DbSet<ProductStock> ProductStocks => Set<ProductStock>();
    public DbSet<IncomingStock> IncomingStocks => Set<IncomingStock>();
    public DbSet<AllocationRelease> AllocationReleases => Set<AllocationRelease>();
    public DbSet<AllocationReleaseLine> AllocationReleaseLines => Set<AllocationReleaseLine>();
    public DbSet<AllocationDraft> AllocationDrafts => Set<AllocationDraft>();
    public DbSet<AllocationDraftLine> AllocationDraftLines => Set<AllocationDraftLine>();
    public DbSet<AllocationDraftIncoming> AllocationDraftIncomings => Set<AllocationDraftIncoming>();
    public DbSet<RepTarget> RepTargets => Set<RepTarget>();
    public DbSet<RepRangeTarget> RepRangeTargets => Set<RepRangeTarget>();
    public DbSet<LocationTarget> LocationTargets => Set<LocationTarget>();
    public DbSet<BasePrice> BasePrices => Set<BasePrice>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<RestrictionGroup> RestrictionGroups => Set<RestrictionGroup>();
    public DbSet<ProductProfile> ProductProfiles => Set<ProductProfile>();
    public DbSet<ProductAttribute> ProductAttributes => Set<ProductAttribute>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<ProductAttributeLink> ProductAttributeLinks => Set<ProductAttributeLink>();
    public DbSet<AlternativeBrand> AlternativeBrands => Set<AlternativeBrand>();
    public DbSet<ProductRange> ProductRanges => Set<ProductRange>();
    public DbSet<RangeProduct> RangeProducts => Set<RangeProduct>();
    public DbSet<AgreedRange> AgreedRanges => Set<AgreedRange>();
    public DbSet<AssignedRange> AssignedRanges => Set<AssignedRange>();
    public DbSet<BuyerStartRange> BuyerStartRanges => Set<BuyerStartRange>();
    public DbSet<RangeProposal> RangeProposals => Set<RangeProposal>();
    public DbSet<ProductReplacement> ProductReplacements => Set<ProductReplacement>();
    public DbSet<PriceTier> PriceTiers => Set<PriceTier>();
    public DbSet<PriceTierProduct> PriceTierProducts => Set<PriceTierProduct>();
    public DbSet<CustomerPriceTier> CustomerPriceTiers => Set<CustomerPriceTier>();
    public DbSet<QuantityBreak> QuantityBreaks => Set<QuantityBreak>();
    public DbSet<Promotion> Promotions => Set<Promotion>();
    public DbSet<RestrictionPermission> RestrictionPermissions => Set<RestrictionPermission>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<Region> Regions => Set<Region>();
    public DbSet<County> Counties => Set<County>();
    public DbSet<Town> Towns => Set<Town>();
    public DbSet<TownMove> TownMoves => Set<TownMove>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<LocationType> LocationTypes => Set<LocationType>();
    public DbSet<ContactType> ContactTypes => Set<ContactType>();
    public DbSet<CustomerAccess> CustomerAccesses => Set<CustomerAccess>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<LocationContact> LocationContacts => Set<LocationContact>();
    public DbSet<LocationProfile> LocationProfiles => Set<LocationProfile>();
    public DbSet<LocationProfileThreshold> LocationProfileThresholds => Set<LocationProfileThreshold>();
    public DbSet<LocationProfileLink> LocationProfileLinks => Set<LocationProfileLink>();
    public DbSet<LocationThreshold> LocationThresholds => Set<LocationThreshold>();
    public DbSet<LocationVisitPlan> LocationVisitPlans => Set<LocationVisitPlan>();
    public DbSet<Rep> Reps => Set<Rep>();
    public DbSet<LocationPosition> LocationPositions => Set<LocationPosition>();
    public DbSet<PermanentClosure> PermanentClosures => Set<PermanentClosure>();
    public DbSet<TemporaryClosure> TemporaryClosures => Set<TemporaryClosure>();
    public DbSet<PlannedAbsence> PlannedAbsences => Set<PlannedAbsence>();
    public DbSet<AbsenceVisit> AbsenceVisits => Set<AbsenceVisit>();
    public DbSet<VisitDue> VisitDues => Set<VisitDue>();
    public DbSet<VisitRequest> VisitRequests => Set<VisitRequest>();
    public DbSet<VisitCampaign> VisitCampaigns => Set<VisitCampaign>();
    public DbSet<CampaignOutcome> CampaignOutcomes => Set<CampaignOutcome>();
    public DbSet<CallOutcome> CallOutcomes => Set<CallOutcome>();
    public DbSet<DueReasonType> DueReasonTypes => Set<DueReasonType>();
    public DbSet<TerritoryAssignment> TerritoryAssignments => Set<TerritoryAssignment>();
    public DbSet<AssignmentBatch> AssignmentBatches => Set<AssignmentBatch>();
    public DbSet<BatchReversal> BatchReversals => Set<BatchReversal>();
    public DbSet<SpecialistAssignment> SpecialistAssignments => Set<SpecialistAssignment>();
    public DbSet<SpecialistScopeGroup> SpecialistScopeGroups => Set<SpecialistScopeGroup>();
    public DbSet<SpecialistScopeProfile> SpecialistScopeProfiles => Set<SpecialistScopeProfile>();
    public DbSet<ManagedArea> ManagedAreas => Set<ManagedArea>();
    public DbSet<Call> Calls => Set<Call>();
    public DbSet<CallStockLine> CallStockLines => Set<CallStockLine>();
    public DbSet<CompetitorNote> CompetitorNotes => Set<CompetitorNote>();
    public DbSet<CompetitorNoteProduct> CompetitorNoteProducts => Set<CompetitorNoteProduct>();
    public DbSet<LocationOrder> LocationOrders => Set<LocationOrder>();
    public DbSet<LocationOrderLine> LocationOrderLines => Set<LocationOrderLine>();
    public DbSet<LocationOrderOffer> LocationOrderOffers => Set<LocationOrderOffer>();
    public DbSet<RemovedOrderLine> RemovedOrderLines => Set<RemovedOrderLine>();
    public DbSet<NotSuppliedLine> NotSuppliedLines => Set<NotSuppliedLine>();
    public DbSet<OrderReplacement> OrderReplacements => Set<OrderReplacement>();
    public DbSet<RepSnapshot> RepSnapshots => Set<RepSnapshot>();
    public DbSet<VisitMove> VisitMoves => Set<VisitMove>();
    public DbSet<BranchOrderHandover> BranchOrderHandovers => Set<BranchOrderHandover>();
    public DbSet<ScheduleConflict> ScheduleConflicts => Set<ScheduleConflict>();
    public DbSet<MultiBranchOrder> MultiBranchOrders => Set<MultiBranchOrder>();
    public DbSet<Despatch> Despatches => Set<Despatch>();
    public DbSet<DespatchLine> DespatchLines => Set<DespatchLine>();
    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<Prospect> Prospects => Set<Prospect>();
    public DbSet<DuplicateMatch> DuplicateMatches => Set<DuplicateMatch>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CustomerAccess>(access =>
        {
            access.HasKey(a => a.ContactId);
            access.Property(a => a.ContactId).ValueGeneratedNever();
            access.HasOne(a => a.Contact).WithOne().HasForeignKey<CustomerAccess>(a => a.ContactId).OnDelete(DeleteBehavior.Restrict);
            access.HasOne(a => a.Location).WithMany().HasForeignKey(a => a.LocationId).OnDelete(DeleteBehavior.Restrict);
            access.Property(a => a.Email).HasMaxLength(254);
            UseCaseSensitiveCollation(access.Property(a => a.RequestedBy).HasMaxLength(Order.MaxSubjectIdLength));
            access.Property(a => a.RequestedAtUtc).HasConversion(UtcDateTime);
            access.Property(a => a.ExpiresAtUtc).HasConversion(UtcDateTime);
            access.Property(a => a.DecisionReason).HasMaxLength(500);
            access.Property(a => a.InvitationHash).HasMaxLength(64);
            access.Property(a => a.SessionHash).HasMaxLength(64);
            access.HasIndex(a => a.SessionHash);
            access.Property(a => a.PasswordHash).HasMaxLength(512);
            access.Property(a => a.SessionEndsUtc).HasConversion(UtcDateTime);
            access.Property(a => a.LockedUntilUtc).HasConversion(UtcDateTime);
            access.Property(a => a.Revision).IsConcurrencyToken();
            access.HasIndex(a => new { a.State, a.RequestedBy });
        });

        modelBuilder.Entity<Region>(region =>
        {
            region.Property(r => r.Name).HasMaxLength(GeographyLevel.MaxNameLength);
            UseCaseSensitiveCollation(region.Property(r => r.NormalizedName).HasMaxLength(GeographyLevel.MaxNameLength));
            region.HasIndex(r => r.NormalizedName).IsUnique();
        });

        modelBuilder.Entity<County>(county =>
        {
            county.Property(c => c.Name).HasMaxLength(GeographyLevel.MaxNameLength);
            UseCaseSensitiveCollation(county.Property(c => c.NormalizedName).HasMaxLength(GeographyLevel.MaxNameLength));
            county.HasOne(c => c.Region).WithMany().HasForeignKey(c => c.RegionId).OnDelete(DeleteBehavior.Restrict);
            county.HasIndex(c => new { c.RegionId, c.NormalizedName }).IsUnique();
        });

        modelBuilder.Entity<Town>(town =>
        {
            town.Property(t => t.Name).HasMaxLength(GeographyLevel.MaxNameLength);
            UseCaseSensitiveCollation(town.Property(t => t.NormalizedName).HasMaxLength(GeographyLevel.MaxNameLength));
            town.HasOne(t => t.County).WithMany().HasForeignKey(t => t.CountyId).OnDelete(DeleteBehavior.Restrict);
            town.HasIndex(t => new { t.CountyId, t.NormalizedName }).IsUnique();
            town.Ignore(t => t.Position);
        });

        modelBuilder.Entity<TownMove>(move =>
        {
            // A town can only be deleted while it has no locations, and then nobody owned anything through it.
            move.HasOne(m => m.Town).WithMany().HasForeignKey(m => m.TownId).OnDelete(DeleteBehavior.Cascade);
            move.HasOne(m => m.FromCounty).WithMany().HasForeignKey(m => m.FromCountyId)
                .OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(move.Property(m => m.MovedById).HasMaxLength(Order.MaxSubjectIdLength));
            move.Property(m => m.MovedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<Customer>(customer =>
        {
            customer.Property(c => c.Name).HasMaxLength(CustomerDirectory.MaxNameLength);
            UseCaseSensitiveCollation(
                customer.Property(c => c.NormalizedName).HasMaxLength(CustomerDirectory.MaxNameLength));
            customer.HasIndex(c => c.NormalizedName).IsUnique().HasFilter("IsProspect = 0").IncludeProperties(c => c.Name);
        });

        modelBuilder.Entity<Location>(location =>
        {
            location.Property(l => l.Name).HasMaxLength(CustomerDirectory.MaxNameLength);
            location.Property(l => l.Address).HasMaxLength(CustomerDirectory.MaxAddressLength);
            UseCaseSensitiveCollation(
                location.Property(l => l.NormalizedName).HasMaxLength(CustomerDirectory.MaxNameLength));
            location.HasOne(l => l.Customer).WithMany().HasForeignKey(l => l.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            location.HasOne(l => l.Town).WithMany().HasForeignKey(l => l.TownId).OnDelete(DeleteBehavior.Restrict);
            location.HasOne(l => l.MainContact).WithMany().HasForeignKey(l => l.MainContactId)
                .OnDelete(DeleteBehavior.Restrict);
            location.HasOne(l => l.Type).WithMany().HasForeignKey(l => l.TypeId).OnDelete(DeleteBehavior.Restrict);
            location.HasOne(l => l.MasterLocation).WithMany().HasForeignKey(l => l.MasterLocationId)
                .OnDelete(DeleteBehavior.Restrict);
            location.HasIndex(l => new { l.CustomerId, l.NormalizedName, l.TownId }).IsUnique()
                .IncludeProperties(l => l.Name);
            location.HasIndex(l => new { l.TownId, l.NormalizedName, l.Id })
                .IncludeProperties(l => new { l.Name, l.CustomerId });
            location.ToTable(table => table.HasCheckConstraint(
                "CK_Locations_NotOwnMaster", "MasterLocationId <> Id"));
        });

        ConfigureDirectoryType(modelBuilder.Entity<LocationType>());
        ConfigureDirectoryType(modelBuilder.Entity<ContactType>());

        modelBuilder.Entity<Contact>(contact =>
        {
            contact.Property(c => c.Name).HasMaxLength(CustomerDirectory.MaxNameLength);
            UseCaseSensitiveCollation(
                contact.Property(c => c.NormalizedName).HasMaxLength(CustomerDirectory.MaxNameLength));
            contact.HasOne(c => c.Customer).WithMany().HasForeignKey(c => c.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            contact.HasOne(c => c.Type).WithMany().HasForeignKey(c => c.TypeId).OnDelete(DeleteBehavior.Restrict);
            contact.HasIndex(c => new { c.CustomerId, c.NormalizedName }).IsUnique().IncludeProperties(c => c.Name);
        });

        modelBuilder.Entity<LocationContact>(link =>
        {
            link.HasKey(l => new { l.LocationId, l.ContactId });
            link.HasOne(l => l.Location).WithMany().HasForeignKey(l => l.LocationId).OnDelete(DeleteBehavior.Restrict);
            link.HasOne(l => l.Contact).WithMany().HasForeignKey(l => l.ContactId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LocationProfile>(profile =>
        {
            profile.Property(p => p.Name).HasMaxLength(LocationProfileRules.MaxNameLength);
            UseCaseSensitiveCollation(
                profile.Property(p => p.NormalizedName).HasMaxLength(LocationProfileRules.MaxNameLength));
            profile.HasIndex(p => p.NormalizedName).IsUnique();
        });

        modelBuilder.Entity<LocationProfileThreshold>(threshold =>
        {
            threshold.HasKey(t => new { t.ProfileId, t.ProductId });
            threshold.HasOne(t => t.Profile).WithMany().HasForeignKey(t => t.ProfileId).OnDelete(DeleteBehavior.Cascade);
            threshold.HasOne(t => t.Product).WithMany().HasForeignKey(t => t.ProductId).OnDelete(DeleteBehavior.Cascade);
            threshold.Property(t => t.Threshold).HasPrecision(9, Quantities.MaxDecimals);
        });

        modelBuilder.Entity<LocationProfileLink>(link =>
        {
            link.HasKey(l => new { l.LocationId, l.ProfileId });
            link.HasOne(l => l.Location).WithMany().HasForeignKey(l => l.LocationId).OnDelete(DeleteBehavior.Cascade);
            link.HasOne(l => l.Profile).WithMany().HasForeignKey(l => l.ProfileId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LocationThreshold>(threshold =>
        {
            threshold.HasKey(t => new { t.LocationId, t.ProductId });
            threshold.HasOne<Location>().WithMany().HasForeignKey(t => t.LocationId).OnDelete(DeleteBehavior.Cascade);
            threshold.HasOne(t => t.Product).WithMany().HasForeignKey(t => t.ProductId).OnDelete(DeleteBehavior.Cascade);
            threshold.Property(t => t.Threshold).HasPrecision(9, Quantities.MaxDecimals);
        });

        modelBuilder.Entity<LocationVisitPlan>(plan =>
        {
            plan.HasKey(p => p.LocationId);
            plan.HasOne<Location>().WithOne().HasForeignKey<LocationVisitPlan>(p => p.LocationId)
                .OnDelete(DeleteBehavior.Cascade);
            UseCaseSensitiveCollation(plan.Property(p => p.ChangedById).HasMaxLength(Order.MaxSubjectIdLength));
            plan.Property(p => p.ChangedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<Rep>(rep =>
        {
            UseCaseSensitiveCollation(rep.Property(r => r.Id).HasMaxLength(Order.MaxSubjectIdLength));
            // SQL Server's default tracking comparer ignores case even for this case-sensitive subject key.
            rep.Property(r => r.Id).Metadata.SetValueComparer(
                new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<string>(
                    (left, right) => left == right, id => StringComparer.Ordinal.GetHashCode(id)));
            rep.Property(r => r.Name).HasMaxLength(Rep.MaxNameLength);
            rep.Property(r => r.DiscountPercent).HasPrecision(4, 2);
            rep.Property(r => r.FreeRevision).IsConcurrencyToken();
        });

        modelBuilder.Entity<LocationPosition>(position =>
        {
            position.HasOne(p => p.Location).WithMany().HasForeignKey(p => p.LocationId)
                .OnDelete(DeleteBehavior.Restrict);
            position.HasOne(p => p.Rep).WithMany().HasForeignKey(p => p.RepId).OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(position.Property(p => p.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(position.Property(p => p.EnteredById).HasMaxLength(Order.MaxSubjectIdLength));
            position.Property(p => p.CapturedAtUtc).HasConversion(UtcDateTime);
            position.Property(p => p.RevertedAtUtc).HasConversion(UtcDateTime);
            position.HasIndex(p => p.LocationId);
            position.HasIndex(p => new { p.LocationId, p.CapturedAtUtc, p.Id })
                .IsDescending(false, true, true)
                .HasFilter("RevertedAtUtc IS NULL")
                .IncludeProperties(p => new { p.RevertedAtUtc, p.RepId, p.Latitude, p.Longitude, p.AccuracyMetres });
            position.HasIndex(p => new { p.RepId, p.SubmissionId }).IsUnique().HasFilter("SubmissionId IS NOT NULL");
        });

        modelBuilder.Entity<PermanentClosure>(closure =>
        {
            closure.HasOne<Location>().WithMany(l => l.PermanentClosures).HasForeignKey(c => c.LocationId)
                .OnDelete(DeleteBehavior.Restrict);

            // A location is closed once at a time.
            closure.HasIndex(c => c.LocationId).IsUnique().HasFilter("ReopenedAtUtc IS NULL");
            UseCaseSensitiveCollation(closure.Property(c => c.ClosedById).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(closure.Property(c => c.ReopenedById).HasMaxLength(Order.MaxSubjectIdLength));
            closure.Property(c => c.ClosedAtUtc).HasConversion(UtcDateTime);
            closure.Property(c => c.ReopenedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<TemporaryClosure>(closure =>
        {
            closure.HasOne(c => c.Location).WithMany().HasForeignKey(c => c.LocationId)
                .OnDelete(DeleteBehavior.Restrict);
            closure.HasIndex(c => new { c.LocationId, c.EndsOn });
            closure.HasOne(c => c.Rep).WithMany().HasForeignKey(c => c.RepId).OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(closure.Property(c => c.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(closure.Property(c => c.ChangedById).HasMaxLength(Order.MaxSubjectIdLength));
            closure.Property(c => c.ChangedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<PlannedAbsence>(absence =>
        {
            absence.HasOne(a => a.Rep).WithMany().HasForeignKey(a => a.RepId).OnDelete(DeleteBehavior.Restrict);
            absence.HasIndex(a => new { a.RepId, a.EndsOn });
            UseCaseSensitiveCollation(absence.Property(a => a.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(absence.Property(a => a.ChangedById).HasMaxLength(Order.MaxSubjectIdLength));
            absence.Property(a => a.ChangedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<AbsenceVisit>(visit =>
        {
            // Both go when the absence is removed, or when the visit due is not in the location's plan any more.
            visit.HasOne(v => v.Absence).WithMany().HasForeignKey(v => v.AbsenceId).OnDelete(DeleteBehavior.Cascade);
            visit.HasOne<VisitDue>().WithMany().HasForeignKey(v => v.VisitDueId).OnDelete(DeleteBehavior.Cascade);
            visit.HasOne(v => v.CoveringRep).WithMany().HasForeignKey(v => v.CoveringRepId)
                .OnDelete(DeleteBehavior.Restrict);
            visit.HasIndex(v => new { v.AbsenceId, v.VisitDueId }).IsUnique();
            UseCaseSensitiveCollation(visit.Property(v => v.CoveringRepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(visit.Property(v => v.DecidedById).HasMaxLength(Order.MaxSubjectIdLength));
            visit.Property(v => v.DecidedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<VisitDue>(due =>
        {
            due.HasOne<Location>().WithMany().HasForeignKey(d => d.LocationId).OnDelete(DeleteBehavior.Restrict);
            due.HasOne<Call>().WithMany().HasForeignKey(d => d.CallId).OnDelete(DeleteBehavior.Restrict);
            due.HasIndex(d => new { d.State, d.EndsOn, d.LocationId });
            due.HasIndex(d => new { d.State, d.ScheduledOn, d.LocationId });
            due.HasIndex(d => new { d.LocationId, d.StartsOn }).IsUnique().HasFilter("IsOneOff = 0");
            due.HasIndex(d => new { d.CampaignId, d.LocationId }).IsUnique().HasFilter("CampaignId IS NOT NULL");
            due.HasOne(d => d.RoutedTo).WithMany().HasForeignKey(d => d.RoutedToId).OnDelete(DeleteBehavior.Restrict);
            due.HasOne(d => d.LeftWith).WithMany().HasForeignKey(d => d.LeftWithId).OnDelete(DeleteBehavior.Restrict);
            due.HasOne(d => d.InheritedFrom).WithMany().HasForeignKey(d => d.InheritedFromId)
                .OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(due.Property(d => d.RoutedToId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(due.Property(d => d.LeftWithId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(due.Property(d => d.InheritedFromId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(due.Property(d => d.SettledById).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(due.Property(d => d.CancelledById).HasMaxLength(Order.MaxSubjectIdLength));
            due.Property(d => d.CancelledAtUtc).HasConversion(UtcDateTime);
            due.Property(d => d.ScheduledAtUtc).HasConversion(UtcDateTime);
            due.Property(d => d.SettledAtUtc).HasConversion(UtcDateTime);
            due.Property(d => d.MissedReason).HasMaxLength(CycleEndRules.MaxReasonLength);
        });

        modelBuilder.Entity<DueReasonType>(type =>
        {
            type.Property(t => t.Name).HasMaxLength(CampaignRules.MaxReasonTypeNameLength);
            UseCaseSensitiveCollation(
                type.Property(t => t.NormalizedName).HasMaxLength(CampaignRules.MaxReasonTypeNameLength));
            type.HasIndex(t => t.NormalizedName).IsUnique();
            type.HasData(DueReasonType.Initial);
        });

        modelBuilder.Entity<VisitRequest>(request =>
        {
            request.HasKey(r => r.VisitDueId);
            request.HasOne(r => r.Visit).WithOne().HasForeignKey<VisitRequest>(r => r.VisitDueId)
                .OnDelete(DeleteBehavior.Cascade);
            request.HasIndex(r => r.Key).IsUnique();
            request.Property(r => r.Reason).HasMaxLength(CampaignRules.MaxReasonLength);
            request.HasOne(r => r.ReasonType).WithMany().HasForeignKey(r => r.ReasonTypeId)
                .OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(request.Property(r => r.CreatedById).HasMaxLength(Order.MaxSubjectIdLength));
            request.Property(r => r.CreatedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<VisitCampaign>(campaign =>
        {
            campaign.HasIndex(c => c.Key).IsUnique();
            campaign.Property(c => c.Name).HasMaxLength(CampaignRules.MaxNameLength);
            campaign.Property(c => c.Reason).HasMaxLength(CampaignRules.MaxReasonLength);
            campaign.HasOne(c => c.ReasonType).WithMany().HasForeignKey(c => c.ReasonTypeId)
                .OnDelete(DeleteBehavior.Restrict);
            campaign.HasMany(c => c.Outcomes).WithOne().HasForeignKey(o => o.CampaignId)
                .OnDelete(DeleteBehavior.Cascade);
            campaign.HasMany(c => c.Visits).WithOne().HasForeignKey(d => d.CampaignId)
                .OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(campaign.Property(c => c.CreatedById).HasMaxLength(Order.MaxSubjectIdLength));
            campaign.Property(c => c.CreatedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<CampaignOutcome>(outcome =>
        {
            outcome.HasIndex(o => new { o.CampaignId, o.Position }).IsUnique();
            outcome.Property(o => o.Name).HasMaxLength(CampaignRules.MaxOutcomeLength);
        });

        modelBuilder.Entity<TerritoryAssignment>(assignment =>
        {
            assignment.HasOne(a => a.Region).WithMany().HasForeignKey(a => a.RegionId).OnDelete(DeleteBehavior.Restrict);
            assignment.HasOne(a => a.County).WithMany().HasForeignKey(a => a.CountyId).OnDelete(DeleteBehavior.Restrict);
            assignment.HasOne(a => a.Town).WithMany().HasForeignKey(a => a.TownId).OnDelete(DeleteBehavior.Restrict);
            assignment.HasOne(a => a.Location).WithMany().HasForeignKey(a => a.LocationId)
                .OnDelete(DeleteBehavior.Restrict);
            assignment.HasOne(a => a.Rep).WithMany().HasForeignKey(a => a.RepId).OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(assignment.Property(a => a.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(assignment.Property(a => a.AssignedById).HasMaxLength(Order.MaxSubjectIdLength));
            assignment.Property(a => a.AssignedAtUtc).HasConversion(UtcDateTime);

            // Ending an assignment that another request has just ended fails instead of ending it twice.
            assignment.Property(a => a.EndedAtUtc).HasConversion(UtcDateTime).IsConcurrencyToken();

            // Each place has at most one current assignment.
            assignment.HasIndex(a => a.RegionId).IsUnique().HasFilter("RegionId IS NOT NULL AND EndedAtUtc IS NULL");
            assignment.HasIndex(a => a.CountyId).IsUnique().HasFilter("CountyId IS NOT NULL AND EndedAtUtc IS NULL");
            assignment.HasIndex(a => a.TownId).IsUnique().HasFilter("TownId IS NOT NULL AND EndedAtUtc IS NULL");
            assignment.HasIndex(a => a.LocationId).IsUnique()
                .HasFilter("LocationId IS NOT NULL AND EndedAtUtc IS NULL");
            assignment.HasIndex(a => new { a.RepId, a.EndedAtUtc })
                .HasDatabaseName("IX_TerritoryAssignments_RepId")
                .IncludeProperties(a => new { a.RegionId, a.CountyId, a.TownId, a.LocationId });
            assignment.ToTable(table => table.HasCheckConstraint(
                "CK_TerritoryAssignments_OnePlace",
                "(CASE WHEN RegionId IS NULL THEN 0 ELSE 1 END) + (CASE WHEN CountyId IS NULL THEN 0 ELSE 1 END) + " +
                "(CASE WHEN TownId IS NULL THEN 0 ELSE 1 END) + (CASE WHEN LocationId IS NULL THEN 0 ELSE 1 END) = 1"));
        });

        modelBuilder.Entity<ManagedArea>(area =>
        {
            UseCaseSensitiveCollation(area.Property(a => a.ManagerId).HasMaxLength(Order.MaxSubjectIdLength));
            area.HasOne(a => a.Region).WithMany().HasForeignKey(a => a.RegionId).OnDelete(DeleteBehavior.Restrict);
            area.HasOne(a => a.County).WithMany().HasForeignKey(a => a.CountyId).OnDelete(DeleteBehavior.Restrict);
            area.HasIndex(a => new { a.ManagerId, a.RegionId }).IsUnique().HasFilter("RegionId IS NOT NULL");
            area.HasIndex(a => new { a.ManagerId, a.CountyId }).IsUnique().HasFilter("CountyId IS NOT NULL");
            area.ToTable(table => table.HasCheckConstraint(
                "CK_ManagedAreas_OnePlace",
                "(CASE WHEN RegionId IS NULL THEN 0 ELSE 1 END) + (CASE WHEN CountyId IS NULL THEN 0 ELSE 1 END) = 1"));
        });

        modelBuilder.Entity<AssignmentBatch>(batch =>
        {
            batch.Property(b => b.Name).HasMaxLength(BatchLimits.MaxNameLength);
            batch.HasOne(b => b.FromRep).WithMany().HasForeignKey(b => b.FromRepId).OnDelete(DeleteBehavior.Restrict);
            batch.HasOne(b => b.ToRep).WithMany().HasForeignKey(b => b.ToRepId).OnDelete(DeleteBehavior.Restrict);
            batch.HasMany(b => b.Assignments).WithOne(a => a.Batch).HasForeignKey(a => a.BatchId)
                .OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(batch.Property(b => b.FromRepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(batch.Property(b => b.ToRepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(batch.Property(b => b.CreatedById).HasMaxLength(Order.MaxSubjectIdLength));
            batch.Property(b => b.CreatedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<BatchReversal>(reversal =>
        {
            reversal.HasOne(r => r.Batch).WithMany(b => b.Reversals).HasForeignKey(r => r.BatchId)
                .OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(reversal.Property(r => r.ReversedById).HasMaxLength(Order.MaxSubjectIdLength));
            reversal.Property(r => r.ReversedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<SpecialistAssignment>(assignment =>
        {
            assignment.HasOne(a => a.Rep).WithMany().HasForeignKey(a => a.RepId).OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(assignment.Property(a => a.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(assignment.Property(a => a.AssignedById).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(assignment.Property(a => a.EndedById).HasMaxLength(Order.MaxSubjectIdLength));
            assignment.Property(a => a.AssignedAtUtc).HasConversion(UtcDateTime);
            assignment.Property(a => a.EndedAtUtc).HasConversion(UtcDateTime);
            assignment.HasMany(a => a.Groups).WithOne(g => g.Assignment).HasForeignKey(g => g.AssignmentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SpecialistScopeGroup>(group =>
        {
            group.HasOne(g => g.Customer).WithMany().HasForeignKey(g => g.CustomerId).OnDelete(DeleteBehavior.Restrict);
            group.HasOne(g => g.Region).WithMany().HasForeignKey(g => g.RegionId).OnDelete(DeleteBehavior.Restrict);
            group.HasOne(g => g.County).WithMany().HasForeignKey(g => g.CountyId).OnDelete(DeleteBehavior.Restrict);
            group.HasOne(g => g.Town).WithMany().HasForeignKey(g => g.TownId).OnDelete(DeleteBehavior.Restrict);
            group.HasOne(g => g.Brand).WithMany().HasForeignKey(g => g.BrandId).OnDelete(DeleteBehavior.Restrict);
            group.HasMany(g => g.Profiles).WithOne().HasForeignKey(p => p.GroupId).OnDelete(DeleteBehavior.Cascade);
            group.ToTable(table => table.HasCheckConstraint(
                "CK_SpecialistScopeGroups_OneArea",
                "(CASE WHEN RegionId IS NULL THEN 0 ELSE 1 END) + (CASE WHEN CountyId IS NULL THEN 0 ELSE 1 END) + " +
                "(CASE WHEN TownId IS NULL THEN 0 ELSE 1 END) <= 1"));
        });

        modelBuilder.Entity<SpecialistScopeProfile>(asked =>
        {
            asked.HasKey(p => new { p.GroupId, p.ProfileId });
            asked.HasOne(p => p.Profile).WithMany().HasForeignKey(p => p.ProfileId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Call>(call =>
        {
            call.HasOne(c => c.Location).WithMany().HasForeignKey(c => c.LocationId).OnDelete(DeleteBehavior.Restrict);
            call.HasOne(c => c.FollowUpOf).WithMany().HasForeignKey(c => c.FollowUpOfId)
                .OnDelete(DeleteBehavior.Restrict);
            call.HasOne<VisitDue>().WithMany().HasForeignKey(c => c.OneOffVisitId).OnDelete(DeleteBehavior.Restrict);
            call.HasOne<RepSnapshot>().WithMany().HasForeignKey(c => c.SnapshotId).OnDelete(DeleteBehavior.Restrict);
            call.HasOne(c => c.Rep).WithMany().HasForeignKey(c => c.RepId).OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(call.Property(c => c.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            call.Property(c => c.CapturedAtUtc).HasConversion(UtcDateTime);
            call.HasIndex(c => new { c.LocationId, c.CapturedAtUtc, c.Id })
                .IncludeProperties(c => new { c.Channel, c.FollowUpOfId, c.RepId });
            call.HasIndex(c => new { c.RepId, c.CapturedAtUtc });
            call.HasIndex(c => new { c.RepId, c.SubmissionId }).IsUnique();
            call.Property(c => c.Revision).IsConcurrencyToken();
            call.Property(c => c.PitchNotes).HasMaxLength(CallLimits.MaxPitchNotesLength);
            call.HasMany(c => c.StockLines).WithOne().HasForeignKey(l => l.CallId).OnDelete(DeleteBehavior.Cascade);
            call.HasMany(c => c.CompetitorNotes).WithOne().HasForeignKey(n => n.CallId).OnDelete(DeleteBehavior.Cascade);
            call.HasMany(c => c.Outcomes).WithOne().HasForeignKey(o => o.CallId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CallOutcome>(outcome =>
        {
            outcome.HasKey(o => new { o.CallId, o.VisitDueId });
            outcome.HasOne<VisitDue>().WithMany().HasForeignKey(o => o.VisitDueId).OnDelete(DeleteBehavior.Restrict);
            outcome.HasOne(o => o.Outcome).WithMany().HasForeignKey(o => o.OutcomeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CompetitorNote>(note =>
        {
            note.HasKey(n => new { n.CallId, n.Number });
            note.Property(n => n.Number).ValueGeneratedNever();
            note.Property(n => n.Text).HasMaxLength(CallLimits.MaxCompetitorNoteLength);
            note.HasOne(n => n.Category).WithMany().HasForeignKey(n => n.CategoryId).OnDelete(DeleteBehavior.Restrict);
            note.HasOne<ProductRange>().WithMany().HasForeignKey(n => n.RangeId).OnDelete(DeleteBehavior.Restrict);
            note.HasMany(n => n.Products).WithOne().HasForeignKey(p => new { p.CallId, p.NoteNumber })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CompetitorNoteProduct>(link =>
        {
            link.HasKey(p => new { p.CallId, p.NoteNumber, p.ProductId });
            link.HasOne(p => p.Product).WithMany().HasForeignKey(p => p.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CallStockLine>(line =>
        {
            line.HasKey(l => new { l.CallId, l.ProductId });
            line.Property(l => l.Count).HasPrecision(13, Quantities.MaxDecimals);
            line.HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<LocationOrder>(order =>
        {
            order.HasOne(o => o.Location).WithMany().HasForeignKey(o => o.LocationId).OnDelete(DeleteBehavior.Restrict);
            order.HasOne(o => o.OrderedBy).WithMany().HasForeignKey(o => o.OrderedById)
                .OnDelete(DeleteBehavior.Restrict);
            order.HasIndex(o => new { o.OrderedById, o.RepId }).HasFilter("OrderedById IS NOT NULL");
            order.HasOne(o => o.Rep).WithMany().HasForeignKey(o => o.RepId).OnDelete(DeleteBehavior.Restrict);
            order.HasOne(o => o.CustomerContact).WithMany().HasForeignKey(o => o.CustomerContactId).OnDelete(DeleteBehavior.Restrict);
            order.HasIndex(o => new { o.CustomerContactId, o.CapturedAtUtc }).HasFilter("CustomerContactId IS NOT NULL");

            // A buyer has one order in progress for each location. 1 is Draft.
            order.HasIndex(o => new { o.CustomerContactId, o.LocationId }).IsUnique()
                .HasFilter("CustomerContactId IS NOT NULL AND State = 1");
            order.ToTable(table => table.HasCheckConstraint(
                "CK_LocationOrders_Taker",
                "(RepId IS NULL AND CustomerContactId IS NOT NULL) OR (RepId IS NOT NULL AND CustomerContactId IS NULL)"));
            order.HasOne(o => o.AttributedRep).WithMany().HasForeignKey(o => o.AttributedRepId)
                .OnDelete(DeleteBehavior.Restrict);
            order.HasOne(o => o.Call).WithMany(c => c.Orders).HasForeignKey(o => o.CallId).OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(order.Property(o => o.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(order.Property(o => o.AttributedRepId).HasMaxLength(Order.MaxSubjectIdLength));
            order.Property(o => o.CapturedAtUtc).HasConversion(UtcDateTime);
            order.HasIndex(o => new { o.LocationId, o.CapturedAtUtc, o.Id })
                .IncludeProperties(o => new { o.CallId, o.State, o.Despatched, o.RepId, o.OrderedById, o.CustomerContactId });
            order.HasIndex(o => new { o.RepId, o.CapturedAtUtc });
            order.HasIndex(o => new { o.State, o.AttributedRepId, o.CapturedAtUtc });
            order.Property(o => o.SubmittedAtUtc).HasConversion(UtcDateTime);
            order.Property(o => o.AcceptedAtUtc).HasConversion(UtcDateTime);

            // Finds the orders that are due at the cut-off, and lists each state for Head Office.
            order.HasIndex(o => new { o.State, o.SubmittedAtUtc });

            // Finds the accepted orders that still wait for goods, among all those that don't. 3 is Accepted, and 2 is All.
            order.HasIndex(o => o.Id).HasFilter("State = 3 AND Despatched <> 2")
                .IncludeProperties(o => new { o.AcceptedAtUtc, o.SubmittedAtUtc, o.CapturedAtUtc });
            order.Property(o => o.Revision).IsConcurrencyToken();
            order.Property(o => o.FlagNote).HasMaxLength(CallLimits.MaxOrderFlagNoteLength);
            order.Property(o => o.HeldAtUtc).HasConversion(UtcDateTime);
            UseCaseSensitiveCollation(order.Property(o => o.HeldById).HasMaxLength(Order.MaxSubjectIdLength));
            order.Property(o => o.HoldNote).HasMaxLength(CallLimits.MaxHoldNoteLength);
            order.HasIndex(o => o.HeldAtUtc).HasFilter("HeldAtUtc IS NOT NULL");
            order.Property(o => o.RejectedAtUtc).HasConversion(UtcDateTime);
            UseCaseSensitiveCollation(order.Property(o => o.RejectedById).HasMaxLength(Order.MaxSubjectIdLength));
            order.Property(o => o.RejectionReason).HasMaxLength(CallLimits.MaxRejectionReasonLength);
            order.HasIndex(o => new { o.RepId, o.SubmissionId }).IsUnique().HasFilter("SubmissionId IS NOT NULL");
            order.HasOne<RepSnapshot>().WithMany().HasForeignKey(o => o.SnapshotId).OnDelete(DeleteBehavior.Restrict);
            order.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Cascade);
            order.HasMany(o => o.Offers).WithOne().HasForeignKey(offer => offer.OrderId).OnDelete(DeleteBehavior.Cascade);
            order.HasMany(o => o.RemovedLines).WithOne().HasForeignKey(l => l.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            order.HasMany(o => o.NotSuppliedLines).WithOne().HasForeignKey(l => l.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
            order.HasMany(o => o.Replacements).WithOne().HasForeignKey(r => r.OrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<LocationOrderLine>(line =>
        {
            line.HasKey(l => new { l.OrderId, l.ProductId, l.IsFree, l.IsReward });
            line.HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);

            // Adds up what reps gave free of charge this month.
            line.HasIndex(l => l.GivenOn).HasFilter("IsFree = 1").IncludeProperties(l => l.Quantity);
            line.Property(l => l.UnitPrice).HasPrecision(18, 2);
            line.Property(l => l.OverridePrice).HasPrecision(18, 2);
            line.Property(l => l.OverrideReason).HasMaxLength(CallLimits.MaxOverrideReasonLength);
            line.Property(l => l.PriceBeforeOverride).HasPrecision(18, 2);
            line.Property(l => l.Quantity).HasPrecision(9, Quantities.MaxDecimals);
            line.Property(l => l.QuantityBeforeRunOut).HasPrecision(9, Quantities.MaxDecimals);

            // Adds up what was ordered of a product in run-out.
            line.HasIndex(l => l.ProductId).IncludeProperties(l => new { l.Quantity, l.Unit, l.QuantityBeforeRunOut });
        });

        modelBuilder.Entity<LocationOrderOffer>(offer =>
        {
            offer.HasKey(o => new { o.OrderId, o.PromotionId });
            offer.HasOne(o => o.Promotion).WithMany().HasForeignKey(o => o.PromotionId).OnDelete(DeleteBehavior.Restrict);

            // Several times one line's quantity can be earned, which needs more digits than a line has.
            offer.Property(o => o.Quantity).HasPrecision(13, Quantities.MaxDecimals);
            offer.Property(o => o.Discount).HasPrecision(18, 2);
            offer.HasMany(o => o.Matches).WithOne().HasForeignKey(match => new { match.OrderId, match.PromotionId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OfferMatch>(match =>
        {
            match.ToTable("OfferMatches");
            match.HasKey(m => new { m.OrderId, m.PromotionId, m.ProductId });
            match.HasOne<CatalogItem>().WithMany().HasForeignKey(m => m.ProductId).OnDelete(DeleteBehavior.Restrict);
            match.Property(m => m.Quantity).HasPrecision(9, Quantities.MaxDecimals);
        });

        modelBuilder.Entity<RemovedOrderLine>(line =>
        {
            line.HasKey(l => new { l.OrderId, l.ProductId });
            line.HasOne<CatalogItem>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<NotSuppliedLine>(line =>
        {
            line.HasKey(l => new { l.OrderId, l.ProductId, l.IsFree, l.IsReward });
            line.HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
            line.Property(l => l.Quantity).HasPrecision(9, Quantities.MaxDecimals);
            line.Property(l => l.UnitPrice).HasPrecision(18, 2);
            line.Property(l => l.RemovedAtUtc).HasConversion(UtcDateTime);
            line.Property(l => l.ToldAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<OrderReplacement>(replacement =>
        {
            replacement.HasKey(r => new { r.OrderId, r.ProductId, r.ReplacementId });
            replacement.HasOne<CatalogItem>().WithMany().HasForeignKey(r => r.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            replacement.HasOne<CatalogItem>().WithMany().HasForeignKey(r => r.ReplacementId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RepSnapshot>(snapshot =>
        {
            snapshot.Property(s => s.Id).ValueGeneratedNever();
            snapshot.HasOne(s => s.Rep).WithMany().HasForeignKey(s => s.RepId).OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(snapshot.Property(s => s.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            snapshot.Property(s => s.TakenAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<BranchOrderHandover>(handover =>
        {
            handover.HasOne(h => h.Rep).WithMany().HasForeignKey(h => h.RepId).OnDelete(DeleteBehavior.Restrict);
            handover.HasOne(h => h.MasterLocation).WithMany().HasForeignKey(h => h.MasterLocationId)
                .OnDelete(DeleteBehavior.Restrict);
            handover.HasOne<RepSnapshot>().WithMany().HasForeignKey(h => h.SnapshotId).OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(handover.Property(h => h.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            handover.Property(h => h.CapturedAtUtc).HasConversion(UtcDateTime);
            handover.HasIndex(h => new { h.RepId, h.SubmissionId }).IsUnique();
        });

        modelBuilder.Entity<VisitMove>(move =>
        {
            move.HasOne(m => m.Rep).WithMany().HasForeignKey(m => m.RepId).OnDelete(DeleteBehavior.Restrict);
            move.HasOne(m => m.Location).WithMany().HasForeignKey(m => m.LocationId).OnDelete(DeleteBehavior.Restrict);
            move.HasOne<RepSnapshot>().WithMany().HasForeignKey(m => m.SnapshotId).OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(move.Property(m => m.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            move.Property(m => m.CapturedAtUtc).HasConversion(UtcDateTime);
            move.HasIndex(m => new { m.RepId, m.SubmissionId }).IsUnique();
            move.HasMany(m => m.Conflicts).WithOne(c => c.Move).HasForeignKey(c => c.MoveId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ScheduleConflict>(conflict =>
        {
            // The history stays when the visit due is not in the location's plan any more.
            conflict.HasOne(c => c.Visit).WithMany().HasForeignKey(c => c.VisitDueId).OnDelete(DeleteBehavior.SetNull);
            conflict.HasOne(c => c.Maker).WithMany().HasForeignKey(c => c.MakerId).OnDelete(DeleteBehavior.Restrict);
            conflict.HasOne(c => c.EndedMaker).WithMany().HasForeignKey(c => c.EndedMakerId)
                .OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(conflict.Property(c => c.MakerId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(conflict.Property(c => c.EndedMakerId).HasMaxLength(Order.MaxSubjectIdLength));
            conflict.Property(c => c.RaisedAtUtc).HasConversion(UtcDateTime);
            conflict.Property(c => c.EndedAtUtc).HasConversion(UtcDateTime);
            conflict.HasIndex(c => c.EndedAtUtc);
            conflict.HasIndex(c => c.MoveId);
            conflict.HasIndex(c => new { c.MoveId, c.VisitDueId })
                .HasDatabaseName("IX_ScheduleConflicts_Open")
                .HasFilter("EndedAtUtc IS NULL")
                .IncludeProperties(c => new
                {
                    c.EndedAtUtc, c.Reason, c.State, c.StartsOn, c.EndsOn, c.ScheduledOn, c.MakerId, c.RaisedAtUtc
                });
        });

        modelBuilder.Entity<MultiBranchOrder>(order =>
        {
            order.HasOne(o => o.MasterLocation).WithMany().HasForeignKey(o => o.MasterLocationId)
                .OnDelete(DeleteBehavior.Restrict);
            order.HasOne(o => o.Rep).WithMany().HasForeignKey(o => o.RepId).OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(order.Property(o => o.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            order.HasOne(o => o.CustomerContact).WithMany().HasForeignKey(o => o.CustomerContactId)
                .OnDelete(DeleteBehavior.Restrict);
            order.HasIndex(o => new { o.MasterLocationId, o.RepId }).IsUnique().HasFilter("RepId IS NOT NULL");
            order.HasIndex(o => new { o.MasterLocationId, o.CustomerContactId }).IsUnique()
                .HasFilter("CustomerContactId IS NOT NULL");
            order.ToTable(table => table.HasCheckConstraint(
                "CK_MultiBranchOrders_Taker",
                "(RepId IS NULL AND CustomerContactId IS NOT NULL) OR (RepId IS NOT NULL AND CustomerContactId IS NULL)"));
            order.Property(o => o.StartedAtUtc).HasConversion(UtcDateTime);
            order.Property(o => o.Revision).IsConcurrencyToken();
            order.HasMany(o => o.Branches).WithOne().HasForeignKey(b => b.OrderId).OnDelete(DeleteBehavior.Cascade);
            order.HasMany(o => o.Lines).WithOne().HasForeignKey(l => l.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MultiBranchOrderBranch>(branch =>
        {
            branch.ToTable("MultiBranchOrderBranches");
            branch.HasKey(b => new { b.OrderId, b.LocationId });
            branch.HasOne(b => b.Location).WithMany().HasForeignKey(b => b.LocationId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<MultiBranchOrderLine>(line =>
        {
            line.ToTable("MultiBranchOrderLines");
            line.HasKey(l => new { l.OrderId, l.ProductId });
            line.HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
            line.Property(l => l.Quantity).HasPrecision(9, Quantities.MaxDecimals);
            line.HasMany(l => l.Adjustments).WithOne().HasForeignKey(a => new { a.OrderId, a.ProductId })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MultiBranchOrderAdjustment>(adjustment =>
        {
            // There is no key to the branch on the order, because SQL Server allows one path of cascading deletes only.
            adjustment.ToTable("MultiBranchOrderAdjustments");
            adjustment.HasKey(a => new { a.OrderId, a.ProductId, a.LocationId });
            adjustment.HasOne(a => a.Location).WithMany().HasForeignKey(a => a.LocationId)
                .OnDelete(DeleteBehavior.Restrict);
            adjustment.Property(a => a.Quantity).HasPrecision(9, Quantities.MaxDecimals);
        });

        modelBuilder.Entity<Despatch>(despatch =>
        {
            despatch.HasOne<LocationOrder>().WithMany(o => o.Despatches).HasForeignKey(d => d.OrderId)
                .OnDelete(DeleteBehavior.Restrict);
            despatch.HasIndex(d => new { d.OrderId, d.SubmissionId }).IsUnique();
            despatch.Property(d => d.RecordedAtUtc).HasConversion(UtcDateTime);
            UseCaseSensitiveCollation(despatch.Property(d => d.RecordedById).HasMaxLength(Order.MaxSubjectIdLength));
            despatch.HasMany(d => d.Lines).WithOne().HasForeignKey(l => l.DespatchId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Lead>(lead =>
        {
            UseCaseSensitiveCollation(lead.Property(l => l.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            lead.HasIndex(l => new { l.RepId, l.SubmissionId }).IsUnique();
            lead.Property(l => l.Description).HasMaxLength(LeadRules.MaxTextLength);
            lead.Property(l => l.Source).HasMaxLength(LeadRules.MaxTextLength);
            lead.Property(l => l.CapturedAtUtc).HasConversion(UtcDateTime);
            lead.Property(l => l.FollowedUpAtUtc).HasConversion(UtcDateTime);
            lead.Property(l => l.ClosedAtUtc).HasConversion(UtcDateTime);
            lead.Property(l => l.ClosedReason).HasMaxLength(LeadRules.MaxTextLength);
            lead.Property(l => l.ConvertedAtUtc).HasConversion(UtcDateTime);
            lead.HasOne(l => l.Prospect).WithOne().HasForeignKey<Prospect>(p => p.LeadId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Prospect>(prospect =>
        {
            UseCaseSensitiveCollation(prospect.Property(p => p.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            prospect.HasIndex(p => new { p.RepId, p.SubmissionId }).IsUnique();
            prospect.Property(p => p.Name).HasMaxLength(CustomerDirectory.MaxNameLength);
            prospect.HasOne(p => p.Town).WithMany().HasForeignKey(p => p.TownId).OnDelete(DeleteBehavior.Restrict);
            prospect.Property(p => p.Notes).HasMaxLength(ProspectRules.MaxNotesLength);
            prospect.Property(p => p.CreatedAtUtc).HasConversion(UtcDateTime);
            prospect.Ignore(p => p.Position);
            prospect.Property(p => p.Address).HasMaxLength(ProspectRules.MaxAddressLength);
            prospect.Property(p => p.MainContact).HasMaxLength(CustomerDirectory.MaxNameLength);
            prospect.HasOne(p => p.LocationType).WithMany().HasForeignKey(p => p.LocationTypeId)
                .OnDelete(DeleteBehavior.Restrict);
            prospect.HasOne(p => p.Location).WithOne().HasForeignKey<Prospect>(p => p.LocationId)
                .OnDelete(DeleteBehavior.Restrict);
            prospect.Property(p => p.ConvertedAtUtc).HasConversion(UtcDateTime);
            prospect.HasOne<LocationOrder>().WithMany().HasForeignKey(p => p.ConvertedByOrderId)
                .OnDelete(DeleteBehavior.Restrict);
            prospect.Property(p => p.ClosedAtUtc).HasConversion(UtcDateTime);
            prospect.HasOne(p => p.DuplicateOf).WithMany().HasForeignKey(p => p.DuplicateOfId)
                .OnDelete(DeleteBehavior.Restrict);
            UseCaseSensitiveCollation(prospect.Property(p => p.CoveredById).HasMaxLength(Order.MaxSubjectIdLength));
            prospect.HasOne(p => p.CoveredBy).WithMany().HasForeignKey(p => p.CoveredById)
                .OnDelete(DeleteBehavior.Restrict);
            prospect.HasOne(p => p.MergedInto).WithMany().HasForeignKey(p => p.MergedIntoId)
                .OnDelete(DeleteBehavior.Restrict);
            prospect.HasMany(p => p.SellingNotes).WithOne().HasForeignKey(n => n.ProspectId)
                .OnDelete(DeleteBehavior.Cascade);
            prospect.HasMany(p => p.SusceptibilityRatings).WithOne().HasForeignKey(r => r.ProspectId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SellingNote>(note =>
        {
            note.ToTable("ProspectSellingNotes");
            note.HasKey(n => new { n.ProspectId, n.Number });
            note.Property(n => n.Number).ValueGeneratedNever();
            note.Property(n => n.Text).HasMaxLength(CallLimits.MaxCompetitorNoteLength);
            note.HasOne(n => n.Category).WithMany().HasForeignKey(n => n.CategoryId).OnDelete(DeleteBehavior.Restrict);
            note.HasOne<ProductRange>().WithMany().HasForeignKey(n => n.RangeId).OnDelete(DeleteBehavior.Restrict);
            note.HasMany(n => n.Products).WithOne().HasForeignKey(p => new { p.ProspectId, p.NoteNumber })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SellingNoteProduct>(link =>
        {
            link.ToTable("ProspectSellingNoteProducts");
            link.HasKey(p => new { p.ProspectId, p.NoteNumber, p.ProductId });
            link.HasOne(p => p.Product).WithMany().HasForeignKey(p => p.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SusceptibilityRating>(rating =>
        {
            rating.ToTable("ProspectSusceptibilityRatings");
            rating.Property(r => r.Notes).HasMaxLength(ProspectRules.MaxSusceptibilityNotesLength);
            rating.Property(r => r.RatedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<DuplicateMatch>(match =>
        {
            match.HasOne(m => m.Prospect).WithMany().HasForeignKey(m => m.ProspectId).OnDelete(DeleteBehavior.Restrict);
            match.HasOne(m => m.Location).WithMany().HasForeignKey(m => m.LocationId).OnDelete(DeleteBehavior.Restrict);
            match.HasOne(m => m.EarlierProspect).WithMany().HasForeignKey(m => m.EarlierProspectId)
                .OnDelete(DeleteBehavior.Restrict);
            match.Property(m => m.FoundAtUtc).HasConversion(UtcDateTime);
            match.Property(m => m.DecidedAtUtc).HasConversion(UtcDateTime);
            UseCaseSensitiveCollation(match.Property(m => m.DecidedById).HasMaxLength(Order.MaxSubjectIdLength));
            match.ToTable(table => table.HasCheckConstraint(
                "CK_DuplicateMatches_OneKind",
                "(LocationId IS NULL AND EarlierProspectId IS NOT NULL) OR (LocationId IS NOT NULL AND EarlierProspectId IS NULL)"));
        });

        modelBuilder.Entity<DespatchLine>(line =>
        {
            line.HasKey(l => new { l.DespatchId, l.ProductId });
            line.Property(l => l.Quantity).HasPrecision(9, Quantities.MaxDecimals);
            line.HasOne(l => l.Product).WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Category>(category =>
        {
            category.Property(c => c.Name).HasMaxLength(ProductCategory.MaxNameLength);
            UseCaseSensitiveCollation(
                category.Property(c => c.NormalizedName).HasMaxLength(ProductCategory.MaxNameLength));
            category.HasOne(c => c.Parent).WithMany().HasForeignKey(c => c.ParentId).OnDelete(DeleteBehavior.Restrict);

            // The first index leaves out categories without a parent, so the second one covers the top level.
            category.HasIndex(c => new { c.ParentId, c.NormalizedName }).IsUnique();
            category.HasIndex(c => c.NormalizedName).IsUnique().HasFilter("ParentId IS NULL");
        });

        modelBuilder.Entity<RestrictionGroup>(group =>
        {
            group.Property(g => g.Name).HasMaxLength(CatalogLimits.MaxRestrictionGroupNameLength);
            UseCaseSensitiveCollation(
                group.Property(g => g.NormalizedName).HasMaxLength(CatalogLimits.MaxRestrictionGroupNameLength));
            group.HasIndex(g => g.NormalizedName).IsUnique();
        });

        ConfigureProductList(modelBuilder.Entity<ProductProfile>());
        ConfigureProductList(modelBuilder.Entity<ProductAttribute>());
        ConfigureProductList(modelBuilder.Entity<Brand>());
        ConfigureProductList(modelBuilder.Entity<Supplier>());

        modelBuilder.Entity<ProductAttributeLink>(link =>
        {
            link.HasKey(l => new { l.ProductId, l.AttributeId });
            link.HasOne<CatalogItem>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Cascade);
            link.HasOne<ProductAttribute>().WithMany().HasForeignKey(l => l.AttributeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AlternativeBrand>(link =>
        {
            link.HasKey(l => new { l.ProductId, l.BrandId });
            link.HasOne<CatalogItem>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Cascade);
            link.HasOne<Brand>().WithMany().HasForeignKey(l => l.BrandId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductRange>(range =>
        {
            range.Property(r => r.Name).HasMaxLength(CatalogLimits.MaxRangeNameLength);
            UseCaseSensitiveCollation(
                range.Property(r => r.NormalizedName).HasMaxLength(CatalogLimits.MaxRangeNameLength));
            range.HasIndex(r => r.NormalizedName).IsUnique().HasFilter("IsArchived = 0");
            range.HasMany(r => r.Products).WithOne().HasForeignKey(l => l.RangeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RangeProduct>(link =>
        {
            link.HasKey(l => new { l.RangeId, l.ProductId });
            link.HasOne<CatalogItem>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BuyerStartRange>(start =>
        {
            start.HasKey(s => new { s.ContactId, s.MasterLocationId });
            start.HasOne<Contact>().WithMany().HasForeignKey(s => s.ContactId).OnDelete(DeleteBehavior.Restrict);
            start.HasOne<Location>().WithMany().HasForeignKey(s => s.MasterLocationId).OnDelete(DeleteBehavior.Restrict);
            start.HasOne<ProductRange>().WithMany().HasForeignKey(s => s.RangeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AgreedRange>(agreed =>
        {
            agreed.HasKey(a => new { a.MasterLocationId, a.RangeId });
            agreed.HasOne(a => a.MasterLocation).WithMany().HasForeignKey(a => a.MasterLocationId)
                .OnDelete(DeleteBehavior.Restrict);
            agreed.HasOne(a => a.Range).WithMany().HasForeignKey(a => a.RangeId).OnDelete(DeleteBehavior.Restrict);
            agreed.Property(a => a.AgreedAtUtc).HasConversion(UtcDateTime);
        });

        modelBuilder.Entity<RangeProposal>(proposal =>
        {
            // A call has one proposal at most.
            proposal.HasOne(p => p.Call).WithOne(c => c.RangeProposal).HasForeignKey<RangeProposal>(p => p.CallId)
                .OnDelete(DeleteBehavior.Restrict);
            proposal.Property(p => p.DecidedAtUtc).HasConversion(UtcDateTime);
            UseCaseSensitiveCollation(proposal.Property(p => p.DecidedById).HasMaxLength(Order.MaxSubjectIdLength));
            proposal.HasMany(p => p.Changes).WithOne().HasForeignKey(c => c.ProposalId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProposedRangeChange>(change =>
        {
            change.ToTable("ProposedRangeChanges");
            change.HasKey(c => new { c.ProposalId, c.RangeId });
            change.Property(c => c.RejectionReason).HasMaxLength(CallLimits.MaxRejectionReasonLength);
            change.HasOne(c => c.Range).WithMany().HasForeignKey(c => c.RangeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductReplacement>(link =>
        {
            link.HasKey(l => new { l.ProductId, l.ReplacementId });
            link.HasOne<CatalogItem>().WithMany().HasForeignKey(l => l.ProductId).OnDelete(DeleteBehavior.Restrict);
            link.HasOne<CatalogItem>().WithMany().HasForeignKey(l => l.ReplacementId).OnDelete(DeleteBehavior.Restrict);
            link.ToTable(table => table.HasCheckConstraint(
                "CK_ProductReplacements_NotItself", "ProductId <> ReplacementId"));
        });

        modelBuilder.Entity<RestrictionPermission>(permission =>
        {
            permission.HasKey(p => new { p.RepId, p.RestrictionGroupId });
            UseCaseSensitiveCollation(permission.Property(p => p.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            permission.HasOne(p => p.Rep).WithMany().HasForeignKey(p => p.RepId).OnDelete(DeleteBehavior.Restrict);
            permission.HasOne(p => p.RestrictionGroup).WithMany().HasForeignKey(p => p.RestrictionGroupId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AssignedRange>(assigned =>
        {
            assigned.HasKey(a => new { a.RepId, a.RangeId });
            UseCaseSensitiveCollation(assigned.Property(a => a.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            assigned.HasOne(a => a.Rep).WithMany().HasForeignKey(a => a.RepId).OnDelete(DeleteBehavior.Restrict);
            assigned.HasOne(a => a.Range).WithMany().HasForeignKey(a => a.RangeId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CatalogItem>(item =>
        {
            UseCaseSensitiveCollation(item.Property(i => i.Sku).HasMaxLength(CatalogLimits.MaxSkuLength));
            item.Property(i => i.Name).HasMaxLength(CatalogLimits.MaxNameLength);
            item.Property(i => i.UnitPrice).HasPrecision(18, 2).IsConcurrencyToken();
            item.Property(i => i.Unit).IsConcurrencyToken();
            item.Property(i => i.MinimumQuantity).HasPrecision(9, Quantities.MaxDecimals);
            item.Property(i => i.QuantityStep).HasPrecision(9, Quantities.MaxDecimals);
            item.HasIndex(i => i.Sku).IsUnique().IncludeProperties(i => new
            {
                i.Name, i.UnitPrice, i.Unit, i.MinimumQuantity, i.QuantityStep, i.RestrictionGroupId, i.HasLeftRange,
                i.MarkedAs, i.ExpectedBack
            });
            item.Property(i => i.MarkedAs).IsConcurrencyToken();
            item.Property(i => i.RunOutQuantity).HasPrecision(12, Quantities.MaxDecimals);
            item.Property(i => i.RunOutSinceUtc).HasConversion(UtcDateTime);
            item.HasOne(i => i.Category).WithMany().HasForeignKey(i => i.CategoryId).OnDelete(DeleteBehavior.Restrict);
            item.HasIndex(i => new { i.CategoryId, i.Sku }).IncludeProperties(i => new
            {
                i.Name, i.UnitPrice, i.Unit, i.MinimumQuantity, i.QuantityStep
            });
            item.HasIndex(i => new { i.Name, i.Sku }).IncludeProperties(i => new
            {
                i.UnitPrice, i.Unit, i.MinimumQuantity, i.QuantityStep, i.CategoryId, i.RestrictionGroupId,
                i.HasLeftRange, i.MarkedAs, i.ExpectedBack
            });
            item.HasOne(i => i.RestrictionGroup).WithMany().HasForeignKey(i => i.RestrictionGroupId)
                .OnDelete(DeleteBehavior.Restrict);
            item.HasOne(i => i.Profile).WithMany().HasForeignKey(i => i.ProfileId).OnDelete(DeleteBehavior.Restrict);
            item.HasOne(i => i.Supplier).WithMany().HasForeignKey(i => i.SupplierId).OnDelete(DeleteBehavior.Restrict);
            item.HasOne(i => i.PrimaryBrand).WithMany().HasForeignKey(i => i.PrimaryBrandId)
                .OnDelete(DeleteBehavior.Restrict);
            item.Property(i => i.WatchedNote).HasMaxLength(CatalogLimits.MaxWatchedNoteLength);
        });

        modelBuilder.Entity<ProductStock>(stock =>
        {
            stock.HasKey(s => s.ProductId);
            stock.HasOne(s => s.Product).WithOne().HasForeignKey<ProductStock>(s => s.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
            stock.Property(s => s.OnHand).HasPrecision(12, Quantities.MaxDecimals);
            stock.Property(s => s.UpdatedAtUtc).HasConversion(UtcDateTime);
            UseCaseSensitiveCollation(stock.Property(s => s.UpdatedById).HasMaxLength(Order.MaxSubjectIdLength));
            stock.Property(s => s.Revision).IsConcurrencyToken();
            stock.ToTable(table => table.HasCheckConstraint("CK_ProductStocks_NonNegative", "OnHand >= 0"));
        });

        modelBuilder.Entity<IncomingStock>(incoming =>
        {
            incoming.HasOne(i => i.Product).WithMany().HasForeignKey(i => i.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
            incoming.Property(i => i.Quantity).HasPrecision(12, Quantities.MaxDecimals);
            incoming.Property(i => i.Note).HasMaxLength(StockLimits.MaxIncomingNoteLength);
            incoming.Property(i => i.RecordedAtUtc).HasConversion(UtcDateTime);
            UseCaseSensitiveCollation(incoming.Property(i => i.RecordedById).HasMaxLength(Order.MaxSubjectIdLength));
            incoming.Property(i => i.RemovedAtUtc).HasConversion(UtcDateTime);
            incoming.HasIndex(i => new { i.ProductId, i.ExpectedOn }).HasFilter("RemovedAtUtc IS NULL");
            incoming.ToTable(table => table.HasCheckConstraint("CK_IncomingStocks_Positive", "Quantity > 0"));
        });

        modelBuilder.Entity<AllocationRelease>(release =>
        {
            release.HasOne(r => r.Product).WithMany().HasForeignKey(r => r.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            release.HasIndex(r => new { r.ProductId, r.SubmissionId }).IsUnique();
            release.Property(r => r.ReleasedAtUtc).HasConversion(UtcDateTime);
            UseCaseSensitiveCollation(release.Property(r => r.ReleasedById).HasMaxLength(Order.MaxSubjectIdLength));
            release.HasMany(r => r.Lines).WithOne().HasForeignKey(l => l.ReleaseId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AllocationReleaseLine>(line =>
        {
            line.HasKey(l => new { l.ReleaseId, l.OrderId });
            line.HasOne(l => l.Order).WithMany().HasForeignKey(l => l.OrderId)
                .OnDelete(DeleteBehavior.Restrict);
            line.Property(l => l.ReleasedQuantity).HasPrecision(12, Quantities.MaxDecimals);
            line.HasIndex(l => l.OrderId);
            line.ToTable(table => table.HasCheckConstraint("CK_AllocationReleaseLines_NonNegative", "ReleasedQuantity >= 0"));
        });

        modelBuilder.Entity<AllocationDraft>(draft =>
        {
            draft.HasKey(d => d.ProductId);
            draft.HasOne(d => d.Product).WithOne().HasForeignKey<AllocationDraft>(d => d.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
            draft.Property(d => d.SavedAtUtc).HasConversion(UtcDateTime);
            UseCaseSensitiveCollation(draft.Property(d => d.SavedById).HasMaxLength(Order.MaxSubjectIdLength));
            draft.Property(d => d.Revision).IsConcurrencyToken();
            draft.HasMany(d => d.Lines).WithOne().HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
            draft.HasMany(d => d.IncludedIncoming).WithOne().HasForeignKey(i => i.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AllocationDraftLine>(line =>
        {
            line.HasKey(l => new { l.ProductId, l.OrderId });
            line.HasOne(l => l.Order).WithMany().HasForeignKey(l => l.OrderId)
                .OnDelete(DeleteBehavior.Restrict);
            line.Property(l => l.AllocatedQuantity).HasPrecision(12, Quantities.MaxDecimals);
            line.ToTable(table => table.HasCheckConstraint("CK_AllocationDraftLines_NonNegative", "AllocatedQuantity >= 0"));
        });

        modelBuilder.Entity<AllocationDraftIncoming>(link =>
        {
            link.HasKey(i => new { i.ProductId, i.IncomingStockId });
            link.HasOne(i => i.IncomingStock).WithMany().HasForeignKey(i => i.IncomingStockId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BasePrice>(price =>
        {
            price.Property(p => p.Price).HasPrecision(18, 2);
            price.Property(p => p.EffectiveFromUtc).HasConversion(UtcDateTime);
            price.HasOne<CatalogItem>().WithMany(i => i.BasePrices).HasForeignKey(p => p.CatalogItemId)
                .OnDelete(DeleteBehavior.Cascade);

            // An item has one price at any moment, and at most one whose start is unknown.
            price.HasIndex(p => new { p.CatalogItemId, p.EffectiveFromUtc }).IsUnique().HasFilter(null);

            // Finds the prices that are due, which are few among every price there has been.
            price.HasIndex(p => p.EffectiveFromUtc).HasFilter("IsScheduled = 1");
        });

        modelBuilder.Entity<PriceTier>(tier =>
        {
            tier.Property(t => t.Name).HasMaxLength(PriceTierRules.MaxNameLength);
            UseCaseSensitiveCollation(tier.Property(t => t.NormalizedName).HasMaxLength(PriceTierRules.MaxNameLength));
            tier.HasIndex(t => t.NormalizedName).IsUnique();
            tier.Property(t => t.PercentOff).HasPrecision(4, 2);
        });

        modelBuilder.Entity<PriceTierProduct>(own =>
        {
            own.HasKey(o => new { o.TierId, o.ProductId });
            own.HasOne(o => o.Tier).WithMany().HasForeignKey(o => o.TierId).OnDelete(DeleteBehavior.Cascade);
            own.HasOne(o => o.Product).WithMany().HasForeignKey(o => o.ProductId).OnDelete(DeleteBehavior.Cascade);
            own.Property(o => o.FixedPrice).HasPrecision(18, 2);
            own.Property(o => o.PercentOff).HasPrecision(4, 2);
            own.Property(o => o.BasePriceWhenSet).HasPrecision(18, 2);
            own.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "CK_PriceTierProducts_OnePrice",
                    "(FixedPrice IS NULL AND PercentOff IS NOT NULL) OR (FixedPrice IS NOT NULL AND PercentOff IS NULL)");
                table.HasCheckConstraint(
                    "CK_PriceTierProducts_BasePriceWhenSet",
                    "(FixedPrice IS NULL AND BasePriceWhenSet IS NULL) OR (FixedPrice IS NOT NULL AND BasePriceWhenSet IS NOT NULL)");
            });
        });

        modelBuilder.Entity<CustomerPriceTier>(link =>
        {
            link.HasKey(l => new { l.CustomerId, l.TierId });
            link.HasOne(l => l.Customer).WithMany().HasForeignKey(l => l.CustomerId).OnDelete(DeleteBehavior.Cascade);
            link.HasOne(l => l.Tier).WithMany().HasForeignKey(l => l.TierId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<QuantityBreak>(quantityBreak =>
        {
            quantityBreak.HasKey(b => new { b.ProductId, b.Unit, b.FromQuantity });
            quantityBreak.HasOne(b => b.Product).WithMany().HasForeignKey(b => b.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
            quantityBreak.Property(b => b.FromQuantity).HasPrecision(9, Quantities.MaxDecimals);
            quantityBreak.Property(b => b.Price).HasPrecision(18, 2);
        });

        modelBuilder.Entity<Promotion>(promotion =>
        {
            promotion.Property(p => p.Name).HasMaxLength(PromotionRules.MaxNameLength);
            UseCaseSensitiveCollation(
                promotion.Property(p => p.NormalizedName).HasMaxLength(PromotionRules.MaxNameLength));
            promotion.HasIndex(p => new { p.EndedAtUtc, p.Id });
            promotion.HasIndex(p => new { p.EndsOn, p.Id }).HasFilter("EndedAtUtc IS NULL");
            promotion.HasIndex(p => new { p.StartsOn, p.EndsOn }).HasFilter("EndedAtUtc IS NULL");
            promotion.HasIndex(p => p.NormalizedName).IsUnique().HasFilter("EndedAtUtc IS NULL");
            promotion.Property(p => p.CreatedAtUtc).HasConversion(UtcDateTime);
            promotion.Property(p => p.EndedAtUtc).HasConversion(UtcDateTime);

            // The names are stored, so they must not change.
            promotion.HasDiscriminator<string>("Shape")
                .HasValue<BuyXGetYPromotion>("BuyXGetY")
                .HasValue<BundlePromotion>("Bundle")
                .HasValue<MixAndMatchPromotion>("MixAndMatch")
                .HasValue<SpendThresholdPromotion>("SpendThreshold");
            promotion.Property("Shape").HasMaxLength(20);

            promotion.HasMany(p => p.PriceTiers).WithOne().HasForeignKey(chosen => chosen.PromotionId)
                .OnDelete(DeleteBehavior.Cascade);
            promotion.HasMany(p => p.Customers).WithOne().HasForeignKey(chosen => chosen.PromotionId)
                .OnDelete(DeleteBehavior.Cascade);

            // Every shape shares the table, so the database lets the columns of each one be empty.
            promotion.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "CK_Promotions_OneTrigger",
                    "Shape <> 'BuyXGetY' OR (TriggerProductId IS NULL AND TriggerRangeId IS NOT NULL) OR (TriggerProductId IS NOT NULL AND TriggerRangeId IS NULL)");
                table.HasCheckConstraint("CK_Promotions_BundlePrice", "Shape <> 'Bundle' OR BundlePrice IS NOT NULL");
                table.HasCheckConstraint(
                    "CK_Promotions_MixAndMatch",
                    "Shape <> 'MixAndMatch' OR (SetQuantity IS NOT NULL AND SetPrice IS NOT NULL AND (RangeId IS NULL OR CategoryId IS NULL))");
                table.HasCheckConstraint(
                    "CK_Promotions_SpendThreshold",
                    "Shape <> 'SpendThreshold' OR (MinimumSpend IS NOT NULL AND OrderDiscount IS NOT NULL)");
                table.HasCheckConstraint("CK_Promotions_Period", "EndsOn IS NULL OR EndsOn >= StartsOn");
            });
        });

        // A promotion without any of these is for everyone, so the last one must not disappear with its tier or customer.
        modelBuilder.Entity<PromotionPriceTier>(chosen =>
        {
            chosen.ToTable("PromotionPriceTiers");
            chosen.HasKey(c => new { c.PromotionId, c.TierId });
            chosen.HasOne(c => c.Tier).WithMany().HasForeignKey(c => c.TierId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PromotionCustomer>(chosen =>
        {
            chosen.ToTable("PromotionCustomers");
            chosen.HasKey(c => new { c.PromotionId, c.CustomerId });
            chosen.HasOne(c => c.Customer).WithMany().HasForeignKey(c => c.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<BuyXGetYPromotion>(promotion =>
        {
            promotion.HasOne(p => p.TriggerProduct).WithMany().HasForeignKey(p => p.TriggerProductId)
                .OnDelete(DeleteBehavior.Restrict);
            promotion.HasOne(p => p.TriggerRange).WithMany().HasForeignKey(p => p.TriggerRangeId)
                .OnDelete(DeleteBehavior.Restrict);
            promotion.HasOne(p => p.RewardProduct).WithMany().HasForeignKey(p => p.RewardProductId)
                .OnDelete(DeleteBehavior.Restrict);
            promotion.Property(p => p.TriggerQuantity).HasPrecision(9, Quantities.MaxDecimals);
            promotion.Property(p => p.RewardQuantity).HasPrecision(9, Quantities.MaxDecimals);
            promotion.Property(p => p.RewardPrice).HasPrecision(18, 2);
        });

        modelBuilder.Entity<BundlePromotion>(promotion =>
        {
            promotion.Property(p => p.BundlePrice).HasPrecision(18, 2);
            promotion.HasMany(p => p.Items).WithOne().HasForeignKey(item => item.PromotionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BundleItem>(item =>
        {
            item.ToTable("BundleItems");
            item.HasKey(i => new { i.PromotionId, i.ProductId });
            item.HasOne(i => i.Product).WithMany().HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.Restrict);
            item.Property(i => i.Quantity).HasPrecision(9, Quantities.MaxDecimals);
        });

        modelBuilder.Entity<MixAndMatchPromotion>(promotion =>
        {
            promotion.Property(p => p.SetPrice).HasPrecision(18, 2);
            promotion.HasOne(p => p.Range).WithMany().HasForeignKey(p => p.RangeId).OnDelete(DeleteBehavior.Restrict);
            promotion.HasOne(p => p.Category).WithMany().HasForeignKey(p => p.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);
            promotion.HasMany(p => p.Products).WithOne().HasForeignKey(product => product.PromotionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MixAndMatchProduct>(product =>
        {
            product.ToTable("MixAndMatchProducts");
            product.HasKey(p => new { p.PromotionId, p.ProductId });
            product.HasOne(p => p.Product).WithMany().HasForeignKey(p => p.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SpendThresholdPromotion>(promotion =>
        {
            promotion.Property(p => p.MinimumSpend).HasPrecision(18, 2);
            promotion.Property(p => p.OrderDiscount).HasPrecision(18, 2);
        });

        modelBuilder.Entity<RepTarget>(target =>
        {
            target.HasKey(t => new { t.RepId, t.PeriodKind, t.Year, t.PeriodNumber });
            target.HasIndex(t => new { t.PeriodKind, t.Year, t.PeriodNumber });
            UseCaseSensitiveCollation(target.Property(t => t.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(target.Property(t => t.UpdatedById).HasMaxLength(Order.MaxSubjectIdLength));
            target.Property(t => t.PeriodKind).HasConversion<int>();
            target.Property(t => t.ValueTarget).HasPrecision(18, 2);
            target.Property(t => t.UnitsTarget).HasPrecision(12, Quantities.MaxDecimals);
            target.Property(t => t.UpdatedAtUtc).HasConversion(UtcDateTime);
            target.HasOne(t => t.Rep).WithMany().HasForeignKey(t => t.RepId).OnDelete(DeleteBehavior.Restrict);
            target.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "CK_RepTargets_Period",
                    "(PeriodKind = 1 AND PeriodNumber >= 1 AND PeriodNumber <= 4) OR (PeriodKind = 2 AND PeriodNumber >= 1 AND PeriodNumber <= 12)");
                table.HasCheckConstraint("CK_RepTargets_Year", "Year >= 2000 AND Year <= 2100");
                table.HasCheckConstraint("CK_RepTargets_HasTarget", "ValueTarget IS NOT NULL OR UnitsTarget IS NOT NULL");
                table.HasCheckConstraint(
                    "CK_RepTargets_Positive",
                    "(ValueTarget IS NULL OR ValueTarget > 0) AND (UnitsTarget IS NULL OR UnitsTarget > 0)");
            });
        });

        modelBuilder.Entity<RepRangeTarget>(target =>
        {
            target.HasKey(t => new { t.RepId, t.RangeId, t.PeriodKind, t.Year, t.PeriodNumber });
            target.HasIndex(t => new { t.RangeId, t.PeriodKind, t.Year, t.PeriodNumber });
            target.HasIndex(t => new { t.PeriodKind, t.Year, t.PeriodNumber });
            UseCaseSensitiveCollation(target.Property(t => t.RepId).HasMaxLength(Order.MaxSubjectIdLength));
            UseCaseSensitiveCollation(target.Property(t => t.UpdatedById).HasMaxLength(Order.MaxSubjectIdLength));
            target.Property(t => t.PeriodKind).HasConversion<int>();
            target.Property(t => t.ValueTarget).HasPrecision(18, 2);
            target.Property(t => t.UnitsTarget).HasPrecision(12, Quantities.MaxDecimals);
            target.Property(t => t.UpdatedAtUtc).HasConversion(UtcDateTime);
            target.HasOne(t => t.Rep).WithMany().HasForeignKey(t => t.RepId).OnDelete(DeleteBehavior.Restrict);
            target.HasOne(t => t.Range).WithMany().HasForeignKey(t => t.RangeId).OnDelete(DeleteBehavior.Restrict);
            target.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "CK_RepRangeTargets_Period",
                    "(PeriodKind = 1 AND PeriodNumber >= 1 AND PeriodNumber <= 4) OR (PeriodKind = 2 AND PeriodNumber >= 1 AND PeriodNumber <= 12)");
                table.HasCheckConstraint("CK_RepRangeTargets_Year", "Year >= 2000 AND Year <= 2100");
                table.HasCheckConstraint("CK_RepRangeTargets_HasTarget", "ValueTarget IS NOT NULL OR UnitsTarget IS NOT NULL");
                table.HasCheckConstraint(
                    "CK_RepRangeTargets_Positive",
                    "(ValueTarget IS NULL OR ValueTarget > 0) AND (UnitsTarget IS NULL OR UnitsTarget > 0)");
            });
        });

        modelBuilder.Entity<LocationTarget>(target =>
        {
            target.HasKey(t => new { t.LocationId, t.PeriodKind, t.Year, t.PeriodNumber });
            target.HasIndex(t => new { t.PeriodKind, t.Year, t.PeriodNumber });
            UseCaseSensitiveCollation(target.Property(t => t.UpdatedById).HasMaxLength(Order.MaxSubjectIdLength));
            target.Property(t => t.PeriodKind).HasConversion<int>();
            target.Property(t => t.ValueTarget).HasPrecision(18, 2);
            target.Property(t => t.UnitsTarget).HasPrecision(12, Quantities.MaxDecimals);
            target.Property(t => t.UpdatedAtUtc).HasConversion(UtcDateTime);
            target.HasOne(t => t.Location).WithMany().HasForeignKey(t => t.LocationId).OnDelete(DeleteBehavior.Restrict);
            target.ToTable(table =>
            {
                table.HasCheckConstraint(
                    "CK_LocationTargets_Period",
                    "(PeriodKind = 1 AND PeriodNumber >= 1 AND PeriodNumber <= 4) OR (PeriodKind = 2 AND PeriodNumber >= 1 AND PeriodNumber <= 12)");
                table.HasCheckConstraint("CK_LocationTargets_Year", "Year >= 2000 AND Year <= 2100");
                table.HasCheckConstraint("CK_LocationTargets_HasTarget", "ValueTarget IS NOT NULL OR UnitsTarget IS NOT NULL");
                table.HasCheckConstraint(
                    "CK_LocationTargets_Positive",
                    "(ValueTarget IS NULL OR ValueTarget > 0) AND (UnitsTarget IS NULL OR UnitsTarget > 0)");
            });
        });

        modelBuilder.Entity<Order>(order =>
        {
            // The sequence is the key because it breaks ties between orders created at the same instant.
            order.HasKey(o => o.Sequence);
            order.HasIndex(o => o.Id).IsUnique();
            UseCaseSensitiveCollation(order.Property(o => o.CustomerSubjectId).HasMaxLength(Order.MaxSubjectIdLength));
            order.Property(o => o.ItemName).HasMaxLength(CatalogLimits.MaxNameLength);
            order.Property(o => o.Quantity).HasPrecision(9, Quantities.MaxDecimals);
            order.Property(o => o.UnitPrice).HasPrecision(18, 2);
            order.Property(o => o.TotalPrice).HasPrecision(18, 2);
            order.Property(o => o.CreatedAtUtc).HasConversion(UtcDateTime);

            // Adds up what customers ordered of a product in run-out.
            order.HasIndex(o => new { o.CatalogItemId, o.CreatedAtUtc }).IncludeProperties(o => new { o.Quantity, o.Unit });

            // One index for each list: a customer's own orders, and every order for administrators. Both
            // include the other columns shown, because SQL Server otherwise reads the table for each page.
            order.HasIndex(o => new { o.CustomerSubjectId, o.CreatedAtUtc, o.Sequence })
                .IncludeProperties(o => new
                {
                    o.Id, o.CatalogItemId, o.ItemName, o.Quantity, o.Unit, o.UnitPrice, o.TotalPrice
                });
            order.HasIndex(o => new { o.CreatedAtUtc, o.Sequence })
                .IncludeProperties(o => new
                {
                    o.Id,
                    o.CustomerSubjectId,
                    o.CatalogItemId,
                    o.ItemName,
                    o.Quantity,
                    o.Unit,
                    o.UnitPrice,
                    o.TotalPrice
                });
        });
    }

    private void ConfigureProductList<TEntry>(EntityTypeBuilder<TEntry> entry) where TEntry : ProductListEntry
    {
        entry.Property(e => e.Name).HasMaxLength(CatalogLimits.MaxListEntryNameLength);
        UseCaseSensitiveCollation(
            entry.Property(e => e.NormalizedName).HasMaxLength(CatalogLimits.MaxListEntryNameLength));
        entry.HasIndex(e => e.NormalizedName).IsUnique();
    }

    private void ConfigureDirectoryType<TType>(EntityTypeBuilder<TType> type) where TType : DirectoryType
    {
        type.Property(t => t.Name).HasMaxLength(CustomerDirectory.MaxNameLength);
        UseCaseSensitiveCollation(type.Property(t => t.NormalizedName).HasMaxLength(CustomerDirectory.MaxNameLength));
        type.HasIndex(t => t.NormalizedName).IsUnique();
    }

    private void UseCaseSensitiveCollation<T>(PropertyBuilder<T> property)
    {
        if (Database.IsSqlServer())
            property.UseCollation(CaseSensitiveCollation);
    }
}
