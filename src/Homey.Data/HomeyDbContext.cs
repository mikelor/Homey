using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Homey.Data;

/// <summary>Stores enums as snake_case text (want_to_tour), matching the docs and readable in SQL.</summary>
public sealed class SnakeEnumConverter<T>() : ValueConverter<T, string>(v => ToSnake(v.ToString()), v => Parse(v))
    where T : struct, Enum
{
    public static string ToSnake(string pascal)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < pascal.Length; i++)
        {
            if (i > 0 && char.IsUpper(pascal[i])) sb.Append('_');
            sb.Append(char.ToLowerInvariant(pascal[i]));
        }
        return sb.ToString();
    }

    public static string[] AllValues() => Enum.GetNames<T>().Select(ToSnake).ToArray();

    private static T Parse(string snake) =>
        Enum.GetNames<T>().Where(n => ToSnake(n) == snake).Select(Enum.Parse<T>).Single();
}

public class HomeyDbContext(DbContextOptions<HomeyDbContext> options) : DbContext(options)
{
    public DbSet<SearchProfile> SearchProfiles => Set<SearchProfile>();
    public DbSet<Member> Members => Set<Member>();
    public DbSet<RatingCategory> RatingCategories => Set<RatingCategory>();
    public DbSet<Property> Properties => Set<Property>();
    public DbSet<HoaFee> HoaFees => Set<HoaFee>();
    public DbSet<HouseholdProperty> HouseholdProperties => Set<HouseholdProperty>();
    public DbSet<StageHistory> StageHistories => Set<StageHistory>();
    public DbSet<Assessment> Assessments => Set<Assessment>();
    public DbSet<Rating> Ratings => Set<Rating>();
    public DbSet<SourceListing> SourceListings => Set<SourceListing>();
    public DbSet<ListingSnapshot> ListingSnapshots => Set<ListingSnapshot>();
    public DbSet<ChangeEvent> ChangeEvents => Set<ChangeEvent>();
    public DbSet<SyncRun> SyncRuns => Set<SyncRun>();
    public DbSet<DigestRun> DigestRuns => Set<DigestRun>();
    public DbSet<BackupRun> BackupRuns => Set<BackupRun>();
    public DbSet<Tour> Tours => Set<Tour>();
    public DbSet<PropertyPhoto> PropertyPhotos => Set<PropertyPhoto>();
    public DbSet<PropertyLink> PropertyLinks => Set<PropertyLink>();
    public DbSet<RelistDismissal> RelistDismissals => Set<RelistDismissal>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<MemberRole>().HaveConversion<SnakeEnumConverter<MemberRole>>();
        b.Properties<Stage>().HaveConversion<SnakeEnumConverter<Stage>>();
        b.Properties<RatingValue>().HaveConversion<SnakeEnumConverter<RatingValue>>();
        b.Properties<FeeFrequency>().HaveConversion<SnakeEnumConverter<FeeFrequency>>();
        b.Properties<FeeSource>().HaveConversion<SnakeEnumConverter<FeeSource>>();
        b.Properties<ListingSource>().HaveConversion<SnakeEnumConverter<ListingSource>>();
        b.Properties<Availability>().HaveConversion<SnakeEnumConverter<Availability>>();
        b.Properties<ChangeEventKind>().HaveConversion<SnakeEnumConverter<ChangeEventKind>>();
        b.Properties<SyncTrigger>().HaveConversion<SnakeEnumConverter<SyncTrigger>>();
        b.Properties<SyncStatus>().HaveConversion<SnakeEnumConverter<SyncStatus>>();
        b.Properties<DigestStatus>().HaveConversion<SnakeEnumConverter<DigestStatus>>();
        b.Properties<BackupStatus>().HaveConversion<SnakeEnumConverter<BackupStatus>>();
        b.Properties<TourStatus>().HaveConversion<SnakeEnumConverter<TourStatus>>();
        b.Properties<TourOutcome>().HaveConversion<SnakeEnumConverter<TourOutcome>>();
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<SearchProfile>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.CostAssumptionsJson).HasColumnType("jsonb");
        });

        m.Entity<Member>(e =>
        {
            e.Property(x => x.DisplayName).HasMaxLength(100);
            e.Property(x => x.Email).HasMaxLength(254);
            e.HasIndex(x => x.Email).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("ck_member_email_lowercase", "email is null or email = lower(email)"));
            e.HasOne<SearchProfile>().WithMany(p => p.Members).HasForeignKey(x => x.SearchProfileId).OnDelete(DeleteBehavior.Cascade);
            Check<Member, MemberRole>(e, nameof(Member.Role));
        });

        m.Entity<RatingCategory>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(60);
            e.Property(x => x.Weight).HasPrecision(6, 2);
            e.HasOne<SearchProfile>().WithMany(p => p.RatingCategories).HasForeignKey(x => x.SearchProfileId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.SearchProfileId, x.Name }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("ck_rating_category_weight", "weight >= 0"));
        });

        m.Entity<Property>(e =>
        {
            e.Property(x => x.MlsNumber).HasMaxLength(40);
            e.Property(x => x.Subdivision).HasMaxLength(120);
            e.HasIndex(x => x.MlsNumber).IsUnique();
            e.Property(x => x.Beds).HasPrecision(4, 1);
            e.Property(x => x.Baths).HasPrecision(4, 1);
            e.Property(x => x.TaxAnnualOverride).HasPrecision(12, 2);
            e.Property(x => x.InsuranceAnnualOverride).HasPrecision(12, 2);
        });

        m.Entity<HoaFee>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.Amount).HasPrecision(10, 2);
            e.HasOne<Property>().WithMany(p => p.HoaFees).HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.PropertyId, x.Source, x.Name }).IsUnique();
            Check<HoaFee, FeeFrequency>(e, nameof(HoaFee.Frequency));
            Check<HoaFee, FeeSource>(e, nameof(HoaFee.Source));
            e.ToTable(t => t.HasCheckConstraint("ck_hoa_fee_amount", "amount >= 0"));
        });

        m.Entity<HouseholdProperty>(e =>
        {
            e.Property(x => x.Nickname).HasMaxLength(40);
            e.Property(x => x.PassReasons).HasColumnType("text[]");
            e.HasOne<SearchProfile>().WithMany().HasForeignKey(x => x.SearchProfileId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Property).WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.SearchProfileId, x.PropertyId }).IsUnique();
            e.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            Check<HouseholdProperty, Stage>(e, nameof(HouseholdProperty.Stage));
            e.ToTable(t => t.HasCheckConstraint("ck_household_property_pass_reasons",
                "pass_reasons <@ ARRAY[" + string.Join(",", PassReasons.All.Select(r => "'" + r + "'")) + "]::text[]"));
        });

        m.Entity<StageHistory>(e =>
        {
            e.Property(x => x.Reasons).HasColumnType("text[]");
            e.HasOne<SearchProfile>().WithMany().HasForeignKey(x => x.SearchProfileId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Member>().WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.SearchProfileId, x.PropertyId, x.At });
            Check<StageHistory, Stage>(e, nameof(StageHistory.ToStage));
        });

        m.Entity<Assessment>(e =>
        {
            e.HasOne<Member>().WithMany().HasForeignKey(x => x.MemberId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.MemberId, x.PropertyId }).IsUnique();
            e.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            e.ToTable(t => t.HasCheckConstraint("ck_assessment_rank", "rank is null or rank > 0"));
        });

        m.Entity<Rating>(e =>
        {
            e.HasKey(x => new { x.AssessmentId, x.CategoryId });
            e.HasOne<Assessment>().WithMany(a => a.Ratings).HasForeignKey(x => x.AssessmentId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<RatingCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            Check<Rating, RatingValue>(e, nameof(Rating.Value));
        });

        m.Entity<RelistDismissal>(e =>
        {
            e.HasOne<Property>().WithMany().HasForeignKey(x => x.LowPropertyId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Property>().WithMany().HasForeignKey(x => x.HighPropertyId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.LowPropertyId, x.HighPropertyId }).IsUnique();
            e.ToTable(t => t.HasCheckConstraint("ck_relist_dismissal_order", "low_property_id < high_property_id"));
        });

        m.Entity<PropertyLink>(e =>
        {
            e.Property(x => x.Site).HasMaxLength(20);
            e.Property(x => x.Url).HasMaxLength(500);
            e.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.PropertyId, x.Url }).IsUnique();
        });

        m.Entity<PropertyPhoto>(e =>
        {
            e.HasKey(x => x.PropertyId);
            e.Property(x => x.MediaKey).HasMaxLength(80);
            e.Property(x => x.ContentType).HasMaxLength(40);
            e.HasOne<Property>().WithOne().HasForeignKey<PropertyPhoto>(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
        });

        m.Entity<SourceListing>(e =>
        {
            e.Property(x => x.SourceKey).HasMaxLength(80);
            e.Property(x => x.ListPrice).HasPrecision(12, 2);
            e.Property(x => x.PreviousListPrice).HasPrecision(12, 2);
            e.Property(x => x.TaxAnnualAmount).HasPrecision(12, 2);
            e.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.Source, x.SourceKey }).IsUnique();
            Check<SourceListing, ListingSource>(e, nameof(SourceListing.Source));
            Check<SourceListing, Availability>(e, nameof(SourceListing.Availability));
        });

        m.Entity<ListingSnapshot>(e =>
        {
            e.Property(x => x.ListPrice).HasPrecision(12, 2);
            e.Property(x => x.PreviousListPrice).HasPrecision(12, 2);
            e.Property(x => x.HoaMonthlyEquivalent).HasPrecision(10, 2);
            e.Property(x => x.TaxAnnualAmount).HasPrecision(12, 2);
            e.HasOne<SourceListing>().WithMany().HasForeignKey(x => x.SourceListingId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.SourceListingId, x.CapturedAt });
            Check<ListingSnapshot, Availability>(e, nameof(ListingSnapshot.Availability));
        });

        m.Entity<ChangeEvent>(e =>
        {
            e.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<SourceListing>().WithMany().HasForeignKey(x => x.SourceListingId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.PropertyId, x.DetectedAt });
            e.HasOne<DigestRun>().WithMany().HasForeignKey(x => x.DigestRunId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.DigestRunId);
            Check<ChangeEvent, ChangeEventKind>(e, nameof(ChangeEvent.Kind));
        });

        m.Entity<SyncRun>(e =>
        {
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => x.StartedAt);
            Check<SyncRun, SyncTrigger>(e, nameof(SyncRun.Trigger));
            Check<SyncRun, SyncStatus>(e, nameof(SyncRun.Status));
        });

        m.Entity<DigestRun>(e =>
        {
            e.Property(x => x.Channel).HasMaxLength(40);
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => x.CreatedAt);
            Check<DigestRun, DigestStatus>(e, nameof(DigestRun.Status));
        });

        m.Entity<BackupRun>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Error).HasMaxLength(500);
            e.HasIndex(x => x.StartedAt);
            Check<BackupRun, BackupStatus>(e, nameof(BackupRun.Status));
        });

        m.Entity<Tour>(e =>
        {
            e.Property(x => x.PreferredTimes).HasMaxLength(500);
            e.Property(x => x.NoteToAgent).HasMaxLength(1000);
            e.Property(x => x.AgentNote).HasMaxLength(1000);
            e.Property(x => x.DeclinedReason).HasMaxLength(500);
            e.HasOne<SearchProfile>().WithMany().HasForeignKey(x => x.SearchProfileId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Member>().WithMany().HasForeignKey(x => x.RequestedByMemberId).OnDelete(DeleteBehavior.SetNull);
            e.HasOne<Member>().WithMany().HasForeignKey(x => x.ConfirmedByMemberId).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => x.ScheduledAt);
            // One open tour per household and home: asking again changes the open one instead of piling up requests.
            e.HasIndex(x => new { x.SearchProfileId, x.PropertyId }).HasDatabaseName("ux_tour_one_open_per_home").IsUnique()
                .HasFilter("status in ('requested','confirmed','declined','rescheduled')");
            Check<Tour, TourStatus>(e, nameof(Tour.Status));
            Check<Tour, TourOutcome>(e, nameof(Tour.Outcome));
        });

        SingularTableNames(m);
    }

    /// <summary>Applied last so every table is singular snake_case (household_property), as in docs/data-model.md.</summary>
    private static void SingularTableNames(ModelBuilder m)
    {
        foreach (var type in m.Model.GetEntityTypes().Select(t => t.ClrType).ToList())
            m.Entity(type).ToTable(SnakeEnumConverter<MemberRole>.ToSnake(type.Name));
    }

    /// <summary>Adds a CHECK constraint so the database refuses values outside the enum.</summary>
    private static void Check<TEntity, TEnum>(EntityTypeBuilder<TEntity> e, string property)
        where TEntity : class where TEnum : struct, Enum
    {
        var column = SnakeEnumConverter<TEnum>.ToSnake(property);
        var values = string.Join(",", SnakeEnumConverter<TEnum>.AllValues().Select(v => "'" + v + "'"));
        e.ToTable(t => t.HasCheckConstraint($"ck_{typeof(TEntity).Name.ToLowerInvariant()}_{column}", $"{column} in ({values})"));
    }
}
