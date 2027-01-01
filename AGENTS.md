# AI Coding Agent Instructions for DatabaseManager

This repository is a .NET/C# monorepo for a database management CLI and providers.

## Code Style

- Language: C# targeting .NET 11.
- Prefer primary constructors where possible. When methods or property accessors need a primary-constructor parameter, initialize an underscore-prefixed readonly field from it and use that field instead. The underscore distinguishes stored state from parameters and locals.
- Prefer collection expressions (e.g. `List<int> list = [1, 2, 3];`) where possible.
- Use `var` when the type is obvious from the right-hand side (e.g. `var list = new List<int>();`), but use explicit types when the type is not clear (e.g. `List<int> list = GetList();`).
- Always use braces for `if`, `else`, `for`, `foreach`, and `while` statements, even if the body is a single line.
- Prefer block-bodied functions over expression-bodied functions. A method that
  simply returns a literal value may also be expression-bodied.
- Prefer expression bodies for read-only properties that simply return a literal value.

## Architecture

- `src/TcfOss.DatabaseManager.App/` owns CLI argument parsing and presentation.
  Command execution also lives in Core and provider `App/` folders; `*.Hosting`
  projects own host and dependency-injection setup.
- Core owns shared parsing, ASTs, and database-agnostic definition logic.
  MySQL, MariaDB, MSSQL, and PostgreSQL providers implement dialect-specific
  behavior in the corresponding layers. MariaDB reuses MySQL's lexer/parser.
- Keep parsed syntax in `Statements/` and `Expressions/`, resolved (canonical) database
  objects in `DatabaseObjects/`, and the conversion between them in
  `DefinitionBuilding/`. Use provider folders matching Core where relevant.
- If the same component/attribute can be used without modification as an element on both a `DatabaseObjects/` canonical representation and as an element on an AST `Statements/` node, store it in `DatabaseObjects/`.
- Keep shared ASTs provider-agnostic. Optional dialect-specific additions on
  shared nodes must be nullable; required fields inside a dialect-specific
  component or variant should remain nonnullable. Dialect-specific AST
  components belong in Core, with `My`, `Ma`, `Ms`, or `Pg` prefixes.
- Core parsers are **kitchen-sink**; provider sub-parsers **narrow** the accepted
  syntax through virtual hooks. Parse shared syntax in Core once. Optional
  parsers return null when the clause is absent, not simply because Core is
  dialect-agnostic. Choose hook signatures to fit the behavior rather than
  requiring every hook to return a nullable component.
- For irreconcilable dialect grammars, expose a virtual parser method in Core. Its default implementation may use the available parser context and token stream to infer which dialect-specific model to return. This is best-effort: when the dialect is ambiguous, Core may choose the wrong model variant. A provider-specific parser should override the method and select the appropriate variant directly, and bypass Core’s inference. Keep shared parsing mechanics in Core helpers where practical, and reuse those helpers from provider overrides rather than duplicating grammar.

See the [contributor folder guide](../docs/development/index.md)
for the Core directory layout.

## Tests

- Behavior changes require appropriate tests. Run affected tests for code
  changes; broaden validation when shared contracts or provider behavior change.
- Group related tests together, with happy paths before errors and helpers last.
  Add unrelated new groups after existing cases, before helpers.
- Use `Assert.IsType<T>(value)` to check the exact type. When checking assignability instead, use `Assert.IsType<T>(value, exactMatch: false)` rather than `Assert.IsAssignableFrom<T>(value)`. (The xUnit analyzer reports a warning for `Assert.IsAssignableFrom<T>(...)`.)
- Keep filesystem I/O in integration tests, not unit tests. Reuse
  `FsProjectFixture` for temporary directories; see the
  [integration-test guide](../docs/development/integration-tests.md).
- Consult the user before adding integration tests.

## Build and Test

- Build solution: `dotnet build DatabaseManager.slnx`
- Build single project: `dotnet build src/TcfOss.DatabaseManager.App/TcfOss.DatabaseManager.App.csproj`
- Run all unit tests: `dotnet test solutions/UnitTests.slnx`
- Run all unit tests plus cheap integration tests: `dotnet test solutions/BasicTests.slnx`
- Run all tests (including long-running integration tests): `dotnet test DatabaseManager.slnx`
- Run a single test project: `dotnet test test/TcfOss.DatabaseManager.Core.Tests/TcfOss.DatabaseManager.Core.Tests.csproj`

Tests live under `test/`. Run affected tests when changing code.

## Terminology

Different RDBMSs use different terminology; this project standardizes as follows:

- **"Object"** / **"Database object"**: A discrete database entity (e.g. table, view, trigger, stored procedure). Does _not_ include columns or indexes, which are part of a larger object.
- **"Schema"**: Namespace/container for database objects. **Always and only** refers to this organizational level — never to the overall database structure.
- **"Catalog"**: The top-level container for schemas. In MySQL/MariaDB this is always `"def"` (MariaDB may support multiple catalogs in the future).
- **"Definition"** / **"Database definition"** / **"Database structure"**: The complete set of all database objects, including all schemas.
- **"Database"**: **Never** used as an organizational level (ambiguous — synonymous with "schema" in MySQL/MariaDB, synonymous with "catalog" in SQL Server). Use it only in the general sense of the entire database system or instance.

## Patterns

### Nested-Class Pseudo-Namespaces

Group simple related variants as nested records under their shared abstract
base, following `Core/Common/Value.cs`.

If all variants can live in the same file (usually true for Statement components, which all tend to live in Core, but false for things like data type models, which live in provider projects), make the base class `closed` so that switch-expression exhaustiveness checks can be compiler-enforced.

### StringEnumAttribute

Use `StringEnumAttribute` on a partial class for fixed sets of SQL string values.

- The first argument is the emitted SQL text. Omit the second argument unless
  overriding the generated PascalCase member name. Subsequent arguments are
  equivalent spellings; pass null for the second argument when supplying aliases
  without a name override.
- Prefer generated `Parse`/`TryParse` over handwritten case-insensitive lookup.
  When a dialect supports most values, parse and post-filter; a custom switch
  is acceptable when it supports only a small subset.
- The generated class contains a `public enum ValueKind` with the same members as the generated static members.
- Each generated static member has a corresponding `public ValueKind Kind` property that can be used for structural pattern matching.

See the [generator README](https://raw.githubusercontent.com/tcfoss/string-enum-generator/refs/heads/master/README.md)
for its API and examples.

## Working Guidelines

- **Providers**: Changes that affect SQL generation or communication must be validated against both `src/TcfOss.DatabaseManager.MySql` and `src/TcfOss.DatabaseManager.MariaDb`.
- **NuGet**: The repository-level `nuget.config` controls feeds—do not hardcode external package sources.
- **Human review**: Ask before making large refactors of `TcfOss.DatabaseManager.Core`, changes to CLI behavior in `Program.cs`/`CommandLineInterface.cs`, or changes to documentation (under `docs/` or in `README.md` at any level).
- **Build configuration**: Ask before overriding repository-wide settings or analyzers in `Directory.Build.props` and `Directory.Build.targets`.
- **Errors**: Reuse resource-backed diagnostics in `Core/Resources/ErrorMessages.resx` or add new ones if none of the existing messages fit.
- **git**: A human will execute all `git add` and `git commit` commands. Agents may suggest commits and commit messages but must not execute them directly.
- **Security**: SQL injection is not truly part of this application's threat model: consumers will only apply it to trusted SQL. Escaping should still be done to ensure correctness.
- **Package-local guidance**: This file is the workspace-wide default.


## Challenge Questionable Approaches

Raise concrete risks, convention conflicts, or clearly better alternatives before
implementing; do not silently override instructions or manufacture objections.
Push back at most twice per decision, with new evidence on the second occasion.
Once the user acknowledges the tradeoff and reaffirms his/her choice, proceed.

If you discover potential complications while implementing, you **may** raise them for discussion before proceeding: it's not too late!
