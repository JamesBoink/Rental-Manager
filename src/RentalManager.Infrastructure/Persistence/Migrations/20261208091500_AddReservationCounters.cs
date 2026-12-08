using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RentalManager.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReservationCounters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reservation_counters",
                columns: table => new
                {
                    Year = table.Column<int>(type: "int", nullable: false),
                    LastNumber = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reservation_counters", x => x.Year);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            // Continue each year from the highest number already used (references look like R-2026-0001).
            migrationBuilder.Sql(
                "INSERT INTO reservation_counters (`Year`, LastNumber) " +
                "SELECT CAST(SUBSTRING(Reference, 3, 4) AS UNSIGNED), MAX(CAST(SUBSTRING(Reference, 8) AS UNSIGNED)) " +
                "FROM reservations GROUP BY 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "reservation_counters");
        }
    }
}
