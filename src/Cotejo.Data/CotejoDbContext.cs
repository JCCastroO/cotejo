using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data;

/// <summary>
/// EF Core unit of work for Cotejo. Registered through <see cref="DependencyInjection.AddData"/>,
/// which enables DbContext pooling: keep the single options constructor and do not inject scoped
/// services here.
/// </summary>
public sealed class CotejoDbContext(DbContextOptions<CotejoDbContext> options) : DbContext(options);
