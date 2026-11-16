using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace FinancialRag.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFilingTimeMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_documents_company_id",
                table: "documents");

            migrationBuilder.AlterColumn<Guid>(
                name: "company_id",
                table: "documents",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "accession_number",
                table: "documents",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "company_name_as_filed",
                table: "documents",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "filing_date",
                table: "documents",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "fiscal_quarter",
                table: "documents",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "metadata_confirmed_at",
                table: "documents",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "metadata_review",
                table: "documents",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "metadata_sources",
                table: "documents",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ticker_as_filed",
                table: "documents",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "context_header",
                table: "document_chunks",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "fiscal_year_end_day",
                table: "companies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "fiscal_year_end_month",
                table: "companies",
                type: "integer",
                nullable: true);

            // PostgreSQL cannot change the expression of a stored generated column (and the GIN index goes with it),
            // so the column is dropped and re-added; existing rows are recomputed.
            migrationBuilder.DropIndex(
                name: "ix_document_chunks_search_vector",
                table: "document_chunks");

            migrationBuilder.DropColumn(
                name: "search_vector",
                table: "document_chunks");

            migrationBuilder.AddColumn<NpgsqlTsVector>(
                name: "search_vector",
                table: "document_chunks",
                type: "tsvector",
                nullable: true,
                computedColumnSql: "to_tsvector('english'::regconfig, coalesce(context_header, '') || ' ' || text)",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "ix_document_chunks_search_vector",
                table: "document_chunks",
                column: "search_vector")
                .Annotation("Npgsql:IndexMethod", "GIN");

            migrationBuilder.CreateTable(
                name: "company_identifiers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    company_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    value = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    valid_from = table.Column<DateOnly>(type: "date", nullable: true),
                    valid_to = table.Column<DateOnly>(type: "date", nullable: true),
                    source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_company_identifiers", x => x.id);
                    table.ForeignKey(
                        name: "fk_company_identifiers_companies_company_id",
                        column: x => x.company_id,
                        principalTable: "companies",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "companies",
                keyColumn: "id",
                keyValue: new Guid("00000000-0000-0000-0000-0000000000c1"),
                columns: new[] { "fiscal_year_end_day", "fiscal_year_end_month" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "companies",
                keyColumn: "id",
                keyValue: new Guid("00000000-0000-0000-0000-0000000000c2"),
                columns: new[] { "fiscal_year_end_day", "fiscal_year_end_month" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "companies",
                keyColumn: "id",
                keyValue: new Guid("00000000-0000-0000-0000-0000000000c3"),
                columns: new[] { "fiscal_year_end_day", "fiscal_year_end_month" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "companies",
                keyColumn: "id",
                keyValue: new Guid("00000000-0000-0000-0000-0000000000c4"),
                columns: new[] { "fiscal_year_end_day", "fiscal_year_end_month" },
                values: new object[] { null, null });

            migrationBuilder.InsertData(
                table: "company_identifiers",
                columns: new[] { "id", "company_id", "kind", "source", "valid_from", "valid_to", "value" },
                values: new object[,]
                {
                    { new Guid("00000000-0000-0000-0000-0000000000d1"), new Guid("00000000-0000-0000-0000-0000000000c2"), "ticker", "seed", null, null, "YNDX" },
                    { new Guid("00000000-0000-0000-0000-0000000000d2"), new Guid("00000000-0000-0000-0000-0000000000c2"), "name", "seed", null, null, "Yandex N.V." }
                });

            migrationBuilder.CreateIndex(
                name: "ix_documents_company_id_filing_date",
                table: "documents",
                columns: new[] { "company_id", "filing_date" });

            migrationBuilder.CreateIndex(
                name: "ix_documents_company_id_period_end",
                table: "documents",
                columns: new[] { "company_id", "period_end" });

            migrationBuilder.CreateIndex(
                name: "ix_documents_organization_id_accession_number",
                table: "documents",
                columns: new[] { "organization_id", "accession_number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_company_identifiers_company_id_kind_value",
                table: "company_identifiers",
                columns: new[] { "company_id", "kind", "value" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_company_identifiers_kind_value",
                table: "company_identifiers",
                columns: new[] { "kind", "value" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "company_identifiers");

            migrationBuilder.DropIndex(
                name: "ix_documents_company_id_filing_date",
                table: "documents");

            migrationBuilder.DropIndex(
                name: "ix_documents_company_id_period_end",
                table: "documents");

            migrationBuilder.DropIndex(
                name: "ix_documents_organization_id_accession_number",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "accession_number",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "company_name_as_filed",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "filing_date",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "fiscal_quarter",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "metadata_confirmed_at",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "metadata_review",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "metadata_sources",
                table: "documents");

            migrationBuilder.DropColumn(
                name: "ticker_as_filed",
                table: "documents");

            migrationBuilder.DropIndex(
                name: "ix_document_chunks_search_vector",
                table: "document_chunks");

            migrationBuilder.DropColumn(
                name: "search_vector",
                table: "document_chunks");

            migrationBuilder.AddColumn<NpgsqlTsVector>(
                name: "search_vector",
                table: "document_chunks",
                type: "tsvector",
                nullable: true,
                computedColumnSql: "to_tsvector('english'::regconfig, text)",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "ix_document_chunks_search_vector",
                table: "document_chunks",
                column: "search_vector")
                .Annotation("Npgsql:IndexMethod", "GIN");

            migrationBuilder.DropColumn(
                name: "context_header",
                table: "document_chunks");

            migrationBuilder.DropColumn(
                name: "fiscal_year_end_day",
                table: "companies");

            migrationBuilder.DropColumn(
                name: "fiscal_year_end_month",
                table: "companies");

            migrationBuilder.AlterColumn<Guid>(
                name: "company_id",
                table: "documents",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_documents_company_id",
                table: "documents",
                column: "company_id");
        }
    }
}
