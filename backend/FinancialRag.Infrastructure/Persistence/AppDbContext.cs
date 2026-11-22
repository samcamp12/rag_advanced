using FinancialRag.Application.Documents;
using FinancialRag.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NpgsqlTypes;

namespace FinancialRag.Infrastructure.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public static readonly Guid DevelopmentOrganizationId = new("00000000-0000-0000-0000-0000000000a1");

    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<CompanyIdentifier> CompanyIdentifiers => Set<CompanyIdentifier>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentVersion> DocumentVersions => Set<DocumentVersion>();
    public DbSet<IngestionJob> IngestionJobs => Set<IngestionJob>();
    public DbSet<IndexProfile> IndexProfiles => Set<IndexProfile>();
    public DbSet<DocumentChunk> DocumentChunks => Set<DocumentChunk>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<RagRun> RagRuns => Set<RagRun>();

    private static readonly ValueConverter<FilingType, string> FilingTypeConverter = new(
        v => UploadValidator.FilingTypeToString(v),
        v => UploadValidator.ParseFilingType(v));

    private static ValueConverter<TEnum, string> LowerEnumConverter<TEnum>() where TEnum : struct, Enum =>
        new(v => StatusNames.ToSnake(v.ToString()), v => Enum.Parse<TEnum>(v.Replace("_", ""), true));

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("vector");

        modelBuilder.Entity<Conversation>(e =>
        {
            e.ToTable("conversations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(200);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.OrganizationId, x.CreatedAt });
        });
        modelBuilder.Entity<RagRun>(e =>
        {
            e.ToTable("rag_runs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Snapshot).HasColumnType("jsonb");
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.OrganizationId, x.ConversationId, x.CreatedAt });
        });

        modelBuilder.Entity<Document>(e =>
        {
            e.ToTable("documents");
            e.HasKey(x => x.Id);
            e.Property(x => x.Title).HasMaxLength(300);
            e.Property(x => x.FilingType).HasConversion(FilingTypeConverter).HasMaxLength(8);
            e.Property(x => x.SourceUrl).HasMaxLength(2000);
            e.Property(x => x.AccessionNumber).HasMaxLength(20);
            e.Property(x => x.TickerAsFiled).HasMaxLength(16);
            e.Property(x => x.CompanyNameAsFiled).HasMaxLength(200);
            e.Property(x => x.MetadataSources).HasColumnType("jsonb");
            e.Property(x => x.MetadataReview).HasColumnType("jsonb");
            e.HasOne(x => x.Company).WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.OrganizationId, x.CompanyId });
            e.HasIndex(x => new { x.CompanyId, x.PeriodEnd });
            e.HasIndex(x => new { x.CompanyId, x.FilingDate });
            // PostgreSQL treats NULLs as distinct, so documents without an accession number do not collide.
            e.HasIndex(x => new { x.OrganizationId, x.AccessionNumber }).IsUnique();
        });

        modelBuilder.Entity<DocumentVersion>(e =>
        {
            e.ToTable("document_versions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.Filename).HasMaxLength(255);
            e.Property(x => x.StoragePath).HasMaxLength(500);
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.Property(x => x.Status).HasConversion(LowerEnumConverter<DocumentVersionStatus>()).HasMaxLength(16);
            e.HasOne(x => x.Document).WithMany(d => d.Versions).HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.OrganizationId, x.Sha256 }).IsUnique();
            e.HasIndex(x => new { x.DocumentId, x.VersionNumber }).IsUnique();
            e.HasIndex(x => x.DocumentId).IsUnique().HasFilter("is_current = true");
        });

        modelBuilder.Entity<IngestionJob>(e =>
        {
            e.ToTable("ingestion_jobs");
            e.HasKey(x => x.Id);
            e.Property(x => x.Status).HasConversion(LowerEnumConverter<IngestionJobStatus>()).HasMaxLength(16);
            e.Property(x => x.Stage).HasMaxLength(32);
            e.Property(x => x.LastError).HasMaxLength(2000);
            e.Property(x => x.LeaseOwner).HasMaxLength(100);
            e.HasOne(x => x.DocumentVersion).WithMany(v => v.Jobs).HasForeignKey(x => x.DocumentVersionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.Status, x.CreatedAt });
        });

        modelBuilder.Entity<IndexProfile>(e =>
        {
            e.ToTable("index_profiles");
            e.HasKey(x => x.Id);
            e.Property(x => x.ParserVersion).HasMaxLength(50);
            e.Property(x => x.ChunkStrategy).HasMaxLength(50);
            e.Property(x => x.EmbeddingModel).HasMaxLength(100);
            e.Property(x => x.Status).HasMaxLength(16);
            e.HasIndex(x => new { x.ParserVersion, x.ChunkStrategy, x.ChunkSize, x.Overlap, x.EmbeddingModel, x.EmbeddingDimensions })
                .IsUnique();
        });

        modelBuilder.Entity<DocumentChunk>(e =>
        {
            e.ToTable("document_chunks");
            e.HasKey(x => x.Id);
            e.Property(x => x.SectionPath).HasMaxLength(1000);
            e.Property(x => x.ContextHeader).HasMaxLength(2000);
            e.Property(x => x.Embedding).HasColumnType($"vector({DocumentChunk.EmbeddingDimensions})");
            e.HasOne<DocumentVersion>().WithMany().HasForeignKey(x => x.DocumentVersionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<IndexProfile>().WithMany().HasForeignKey(x => x.IndexProfileId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.DocumentVersionId, x.IndexProfileId, x.ChunkNumber }).IsUnique();
            e.Property<NpgsqlTsVector>("SearchVector")
                .HasColumnName("search_vector")
                .HasComputedColumnSql("to_tsvector('english'::regconfig, coalesce(context_header, '') || ' ' || text)", stored: true);
            e.HasIndex("SearchVector").HasMethod("GIN");
        });

        modelBuilder.Entity<Organization>(e =>
        {
            e.ToTable("organizations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200);
            e.HasData(new Organization
            {
                Id = DevelopmentOrganizationId,
                Name = "Development Organization",
                CreatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            });
        });

        modelBuilder.Entity<Company>(e =>
        {
            e.ToTable("companies");
            e.HasKey(x => x.Id);
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Ticker).HasMaxLength(16);
            e.Property(x => x.Cik).HasMaxLength(10);
            e.HasIndex(x => x.Ticker).IsUnique();
            e.HasMany(x => x.Identifiers).WithOne().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Cascade);
            e.HasData(
                Seed("00000000-0000-0000-0000-0000000000c1", "Circle Internet Group", "CRCL"),
                Seed("00000000-0000-0000-0000-0000000000c2", "Nebius Group", "NBIS"),
                Seed("00000000-0000-0000-0000-0000000000c3", "IREN Limited", "IREN"),
                Seed("00000000-0000-0000-0000-0000000000c4", "Bloom Energy", "BE"));
        });

        modelBuilder.Entity<CompanyIdentifier>(e =>
        {
            e.ToTable("company_identifiers");
            e.HasKey(x => x.Id);
            e.Property(x => x.Kind).HasConversion(LowerEnumConverter<CompanyIdentifierKind>()).HasMaxLength(16);
            e.Property(x => x.Value).HasMaxLength(200);
            e.Property(x => x.Source).HasMaxLength(16);
            e.HasIndex(x => new { x.CompanyId, x.Kind, x.Value }).IsUnique();
            e.HasIndex(x => new { x.Kind, x.Value });
            // Nebius Group N.V. filed as Yandex N.V. (ticker YNDX) before it was renamed.
            e.HasData(
                new CompanyIdentifier
                {
                    Id = new Guid("00000000-0000-0000-0000-0000000000d1"),
                    CompanyId = new Guid("00000000-0000-0000-0000-0000000000c2"),
                    Kind = CompanyIdentifierKind.Ticker,
                    Value = "YNDX",
                    Source = "seed",
                },
                new CompanyIdentifier
                {
                    Id = new Guid("00000000-0000-0000-0000-0000000000d2"),
                    CompanyId = new Guid("00000000-0000-0000-0000-0000000000c2"),
                    Kind = CompanyIdentifierKind.Name,
                    Value = "Yandex N.V.",
                    Source = "seed",
                });
        });
    }

    private static Company Seed(string id, string name, string ticker) =>
        new() { Id = new Guid(id), Name = name, Ticker = ticker };
}
