# ORA-06502 with fixed-length CHAR in Oracle.EntityFrameworkCore 10.23.26400

Single-file repro ([CharFixedLengthSizeRepro.cs](CharFixedLengthSizeRepro.cs)), `net10.0` only.

Oracle.EntityFrameworkCore 10.23.26400 reads generated values back with `RETURNING ... INTO`. For a fixed-length `CHAR` column the output parameter `Size` is left at 0, so the insert fails with `ORA-06502`. 10.23.26301 reads the values through a REF CURSOR and works.

## What the program does

1. Recreates two identical tables, `CHAR_FIXED_LENGTH_REPRO` and `CHAR_FIXED_LENGTH_DEFAULT_REPRO`, each `(ID NUMBER(10), CHAR_FIXED_LENGTH CHAR(10) DEFAULT 'DEFAULT' NOT NULL)`.
2. Maps `CHAR_FIXED_LENGTH` with `HasMaxLength(10).IsUnicode(false).IsFixedLength()` plus either:
   - `HasDefaultValueSql("'DEFAULT'")` (case 1), or
   - `HasDefaultValue()` (case 2).
3. For each case, inserts one entity without setting that property, inside a transaction that is never committed.
4. Prints how the generated value was read back (output parameter type and size, or REF CURSOR) and the result of `SaveChanges`.

## Requirements

- .NET 10 SDK
- An Oracle database and a user allowed to create tables

## Run

Connection string format: `User Id=<user>;Password=<password>;Data Source=<host>:<port>/<service>`

```bash
export ORA_CS='User Id=system;Password=secret;Data Source=localhost:1521/FREEPDB1'

# 10.23.26400: fails with ORA-06502
dotnet run CharFixedLengthSizeRepro.cs

# 10.23.26301: works
dotnet run CharFixedLengthSizeRepro.cs -p:OracleEfVersion=10.23.26301
```

The connection string can also be passed as the first argument after `--`. Set `REPRO_LOG=1` to print the SQL of each command.

## Expected output

10.23.26400:

```
Oracle Database 23.26.1.0.0, .NET 10.0.14, Oracle.EntityFrameworkCore 10.0.23.1-20260923
CHAR_FIXED_LENGTH is CHAR(10) DEFAULT 'DEFAULT' and is not set by the program: EF Core must read it back.

1) HasDefaultValueSql("'DEFAULT'")
   WRONG: RETURNING ... INTO, output parameter CHAR_FIXED_LENGTH: output Char, Size=0
   SaveChanges failed: ORA-06502: PL/SQL: value or conversion error: character string buffer too small
ORA-06512: at line 2

2) HasDefaultValue()
   WRONG: RETURNING ... INTO, output parameter CHAR_FIXED_LENGTH: output Char, Size=0
   SaveChanges failed: ORA-06502: PL/SQL: value or conversion error: character string buffer too small
ORA-06512: at line 2
```

10.23.26301:

```
Oracle Database 23.26.1.0.0, .NET 10.0.14, Oracle.EntityFrameworkCore 10.0.23.1-20260804
CHAR_FIXED_LENGTH is CHAR(10) DEFAULT 'DEFAULT' and is not set by the program: EF Core must read it back.

1) HasDefaultValueSql("'DEFAULT'")
   OK: read back 'DEFAULT   '; generated values read with 1 REF CURSOR(s), no RETURNING ... INTO

2) HasDefaultValue()
   OK: read back 'DEFAULT   '; generated values read with 1 REF CURSOR(s), no RETURNING ... INTO
```
