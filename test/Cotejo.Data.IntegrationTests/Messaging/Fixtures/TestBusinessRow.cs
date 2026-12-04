using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Cotejo.Data.IntegrationTests.Messaging.Fixtures;

/// <summary>
/// A test-only "business change": a row of <c>outbox_writer_tests.business_rows</c>, a table created
/// by the test fixture with raw SQL. It is added to the model of <see cref="CotejoDbContext"/> only in
/// tests, through <see cref="TestBusinessModelCustomizer"/>, so production mappings and migrations
/// never see it.
/// </summary>
public sealed class TestBusinessRow(Guid id, string name)
{
    public const string Schema = "outbox_writer_tests";
    public const string Table = "business_rows";

    public const string CreateTableSql =
        $"CREATE SCHEMA {Schema}; CREATE TABLE {Schema}.{Table} (id uuid PRIMARY KEY, name text NOT NULL);";

    public Guid Id { get; private set; } = id;

    public string Name { get; private set; } = name;
}

/// <summary>
/// Adds <see cref="TestBusinessRow"/> to the model on top of the production configuration. Plugged in
/// with <c>ReplaceService&lt;IModelCustomizer, TestBusinessModelCustomizer&gt;()</c>.
/// </summary>
public sealed class TestBusinessModelCustomizer(ModelCustomizerDependencies dependencies)
    : RelationalModelCustomizer(dependencies)
{
    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);

        modelBuilder.Entity<TestBusinessRow>(row =>
        {
            row.ToTable(TestBusinessRow.Table, TestBusinessRow.Schema);
            row.HasKey(r => r.Id);
            row.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
            row.Property(r => r.Name).HasColumnName("name");
        });
    }
}
