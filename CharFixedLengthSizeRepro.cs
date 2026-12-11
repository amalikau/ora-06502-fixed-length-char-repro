#:property TargetFramework=net10.0
#:property PublishAot=false
#:property OracleEfVersion=10.23.26400
#:package Oracle.EntityFrameworkCore@$(OracleEfVersion)

// Repro: ORA-06502 when EF Core reads back a fixed-length CHAR column after INSERT.
// 10.23.26400 uses RETURNING ... INTO and leaves OracleParameter.Size == 0 for the CHAR output parameter.
// 10.23.26301 reads generated values through a REF CURSOR and works.
//
// Usage (net10.0 only):
//   dotnet run CharFixedLengthSizeRepro.cs -- "User Id=...;Password=...;Data Source=..."
//   dotnet run CharFixedLengthSizeRepro.cs -p:OracleEfVersion=10.23.26301 -- "User Id=...;..."
// The connection string can also be set in ORA_CS; REPRO_LOG=1 prints the SQL of each command.

using System.Data;
using System.Data.Common;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Oracle.ManagedDataAccess.Client;

var cs = args.FirstOrDefault() ?? Environment.GetEnvironmentVariable("ORA_CS")
         ?? throw new ArgumentException("Pass the connection string as first argument or in ORA_CS");

await using (var conn = new OracleConnection(cs))
{
    await conn.OpenAsync();
    Console.WriteLine($"Oracle Database {conn.ServerVersion}, .NET {Environment.Version}, " +
                      $"Oracle.EntityFrameworkCore {Version(typeof(OracleDbContextOptionsExtensions))}");

    await using var cmd = conn.CreateCommand();
    foreach (var sql in new[]
             {
                 "BEGIN EXECUTE IMMEDIATE 'DROP TABLE CHAR_FIXED_LENGTH_REPRO'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;",
                 "CREATE TABLE CHAR_FIXED_LENGTH_REPRO (ID NUMBER(10) PRIMARY KEY, CHAR_FIXED_LENGTH CHAR(10) DEFAULT 'DEFAULT' NOT NULL)",
                 "BEGIN EXECUTE IMMEDIATE 'DROP TABLE CHAR_FIXED_LENGTH_DEFAULT_REPRO'; EXCEPTION WHEN OTHERS THEN IF SQLCODE != -942 THEN RAISE; END IF; END;",
                 "CREATE TABLE CHAR_FIXED_LENGTH_DEFAULT_REPRO (ID NUMBER(10) PRIMARY KEY, CHAR_FIXED_LENGTH CHAR(10) DEFAULT 'DEFAULT' NOT NULL)",
             })
    {
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}

Console.WriteLine("CHAR_FIXED_LENGTH is CHAR(10) DEFAULT 'DEFAULT' and is not set by the program: EF Core must read it back.");

await Insert("1) HasDefaultValueSql(\"'DEFAULT'\")", ctx => ctx.CharFixedLengthRepros,
    new CharFixedLengthRepro { Id = 1 }, e => e.CharFixedLength);
await Insert("2) HasDefaultValue()", ctx => ctx.CharFixedLengthDefaultRepros,
    new CharFixedLengthDefaultRepro { Id = 1 }, e => e.CharFixedLength);

async Task Insert<T>(string title, Func<ReproContext, DbSet<T>> set, T entity, Func<T, string?> value) where T : class
{
    Console.WriteLine();
    Console.WriteLine(title);
    await using var ctx = new ReproContext(cs);
    await using var tx = await ctx.Database.BeginTransactionAsync();   // never committed
    set(ctx).Add(entity);
    OutputParameters.Reset();

    try
    {
        await ctx.SaveChangesAsync();
        Console.WriteLine($"   OK: read back '{value(entity)}'; {OutputParameters.Describe()}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"   WRONG: {OutputParameters.Describe()}");
        Console.WriteLine($"   SaveChanges failed: {ex.GetBaseException().Message}");
        Environment.ExitCode = 1;
    }
}

static string Version(Type t) =>
    t.Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";


// Before each INSERT runs, saves type and size of the output parameter that receives each RETURNING column
public class OutputParameters : DbCommandInterceptor
{
    public static readonly Dictionary<string, string> Last = new();
    public static int Cursors;

    public static void Reset()
    {
        Last.Clear();
        Cursors = 0;
    }

    public static string Describe() => Cursors > 0
        ? $"generated values read with {Cursors} REF CURSOR(s), no RETURNING ... INTO"
        : "RETURNING ... INTO, output parameter " + string.Join("; ", Last.Select(kv => $"{kv.Key}: {kv.Value}"));

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    static void Record(DbCommand command)
    {
        if (!command.CommandText.Contains("INSERT") && !command.CommandText.Contains("UPDATE")) return;
        var outputs = command.Parameters.Cast<OracleParameter>()
                             .Where(p => p.Direction != ParameterDirection.Input && !p.ParameterName.Contains("cnt"))   // row counts
                             .ToList();
        Cursors = outputs.Count(p => p.OracleDbType == OracleDbType.RefCursor);
        var returning = Regex.Match(command.CommandText, @"RETURNING\s+(.+?)\s+(INTO|BULK)", RegexOptions.Singleline);
        if (!returning.Success || Cursors > 0) return;
        var columns = returning.Groups[1].Value.Split(',').Select(c => c.Trim().Trim('"')).ToList();
        for (var i = 0; i < columns.Count && i < outputs.Count; i++)
        {
            var p = outputs[i];
            Last[columns[i]] = p.CollectionType == OracleCollectionType.PLSQLAssociativeArray
                ? $"output {p.OracleDbType}, array, ArrayBindSize={(p.ArrayBindSize == null ? "null" : $"[{string.Join(",", p.ArrayBindSize)}]")}"
                : $"output {p.OracleDbType}, Size={p.Size}";
        }
    }
}

public class CharFixedLengthRepro
{
    public int Id { get; set; }
    public string? CharFixedLength { get; set; }
}

public class CharFixedLengthDefaultRepro
{
    public int Id { get; set; }
    public string? CharFixedLength { get; set; }
}

public class ReproContext(string cs) : DbContext
{
    public DbSet<CharFixedLengthRepro> CharFixedLengthRepros => Set<CharFixedLengthRepro>();
    public DbSet<CharFixedLengthDefaultRepro> CharFixedLengthDefaultRepros => Set<CharFixedLengthDefaultRepro>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.UseOracle(cs)
            .AddInterceptors(new OutputParameters())
            .LogTo(s =>
                {
                    if (Environment.GetEnvironmentVariable("REPRO_LOG") == "1")
                    {
                        Console.WriteLine(s);
                    }
                },
                [RelationalEventId.CommandExecuted, RelationalEventId.CommandError]);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CharFixedLengthRepro>(e =>
        {
            e.ToTable("CHAR_FIXED_LENGTH_REPRO");

            e.Property(p => p.Id)
                .HasColumnName("ID")
                .ValueGeneratedNever();
    
            e.Property(p => p.CharFixedLength)
                .HasColumnName("CHAR_FIXED_LENGTH")
                .HasMaxLength(10)
                .IsUnicode(false)
                .IsFixedLength()
                .HasDefaultValueSql("'DEFAULT'");
        });

        modelBuilder.Entity<CharFixedLengthDefaultRepro>(e =>
        {
            e.ToTable("CHAR_FIXED_LENGTH_DEFAULT_REPRO");

            e.Property(p => p.Id)
                .HasColumnName("ID")
                .ValueGeneratedNever();

            e.Property(p => p.CharFixedLength)
                .HasColumnName("CHAR_FIXED_LENGTH")
                .HasMaxLength(10)
                .IsUnicode(false)
                .IsFixedLength()
                .HasDefaultValue();
        });
    }
}