# Docs tools

`ApiIndex` regenerates the flat listing [public-api-index.tsv](public-api-index.tsv) of every public symbol (file, line,
signature, description) from the library sources, and checks it against the PublicAPI files. The hand-written
descriptions are in [api-descriptions.txt](api-descriptions.txt).

The tool can also fill a Markdown symbol index between `generated` markers in `docs/start-here.md`. The repository no
longer ships that file, so by default only the listing is written; the Markdown steps below apply only if you restore
such a file.

## Regenerate

From the repository root:

```sh
dotnet run --project docs/tools/ApiIndex -c Release
```

Run it after any change under `src/EccentricWare.Web3.RPC/`. It finds the repository root by walking up from the current
directory to `EccentricWare.Web3.RPC.slnx`; pass `--repo <path>` to point it elsewhere.

| Option | Effect |
|---|---|
| (none) | Writes `public-api-index.tsv`, and the text between the `generated` markers in `docs/start-here.md` when that file exists. |
| `--check` | Writes nothing; exits 1 if the listing (or `docs/start-here.md`, when it exists) is stale. |
| `--strict` | Also exits 1 when a symbol has no hand-written description. |
| `--draft <file>` | Writes a stub line (key plus the first XML summary sentence, with the full summary as a comment) for each symbol that has no description. |
| `--verbose` | Lists each PublicAPI entry matched to a compiler-generated member. |

The exit code is 1 when a check fails: a PublicAPI entry missing from the index, an index item missing from the
PublicAPI files, or a description key that names no symbol.

## What it does

1. Parses every `*.cs` file under `src/EccentricWare.Web3.RPC/` (skipping `bin/` and `obj/`) with Roslyn syntax trees.
   It needs no compilation, so it runs on a broken build too.
2. Collects public types (including public types nested in public types) and their public members. Interface members
   and enum members count as public; protected members count only in unsealed, non-static classes. It records each
   symbol's file, the line of its identifier, a compact C# signature (attributes and comments stripped) and the XML
   `<summary>`. Positional record parameters become properties at the parameter's line.
3. Cross-checks the result against `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`. Every entry must match a
   declaration (by type, member name, and each parameter's name and type with namespaces stripped) or a member the
   compiler generates in its exact shape: record `Equals(T)`, `Equals(object)`, `GetHashCode()`, `ToString()`, `==`,
   `!=`, `<Clone>$`, `Deconstruct`, and the parameterless constructor of a struct or of a class that declares none. It also reports index items that the PublicAPI files lack.
4. Merges the descriptions from [api-descriptions.txt](api-descriptions.txt) and rewrites the marked sections of
   `docs/start-here.md` when it exists. A symbol without a description falls back to the first sentence of its XML summary, and the tool
   lists it.

At version 0.1.0 the check reports 1,008 PublicAPI entries: 910 matched to declarations, 98 to compiler-generated members,
0 missing and 0 extra.

## api-descriptions.txt

One `key => text` per line; `#` starts a comment. Keys are stable across file moves and line changes:

| Symbol | Key |
|---|---|
| Type | full name without the `EccentricWare.Web3.RPC.` prefix: `Parsing.RpcParser`, `RpcOptions.Builder` |
| Method, constructor, operator | type key, name, parameter types as written: `Parsing.RpcParser.TryParseRequest(ReadOnlySpan<byte>, in RpcParseContext, out RpcEnvelope, out RpcParseError)` |
| Property, field, enum member | type key and name: `RpcEnvelope.Count` |
| Indexer | `RpcEnvelope.this[int]` |

Directives:

- `!order (root), Parsing, ...` sets the namespace order in the index.
- `!values <type key>` gives an enum a member table with values and descriptions; other enums list their member names on one line.
- `!placeholder <type key> => <phase>` shows the type as one line, "Placeholder until <phase>", without members.
- `!internal <simple type name> => <role>` adds a row to the "Key internals" table. Nested types use their own simple name, such as `MessageWalk`. The first type found with that name wins.

When you add a public member, run with `--draft`, write its line, and rerun. When you rename or remove one, the tool
reports the orphaned key.

## Why Roslyn

- The codebase-memory graph returns line ranges but no signatures or accessibility, and it collapses overloads: for the
  `RpcBufferPool` constructor it reports the internal overload (line 99) and drops the public one (line 87). It cannot
  produce the index.
- A regex script cannot reliably handle multi-line parameter lists, default values, nested and partial types, records
  and expression-bodied members.
- Roslyn syntax trees handle all of these exactly and need no build of the library.

The project uses `Microsoft.CodeAnalysis.CSharp` 5.0.0 (the compiler major in SDK 10.0.1xx), restored only for
`docs/tools/ApiIndex`. `docs/tools/Directory.Build.props` and `Directory.Packages.props` stop MSBuild importing the
repository's build settings and central package versions, so the tool adds nothing to the library, its tests or the
solution. Its `bin/` and `obj/` are git-ignored.

## Limits

- `shortcut: syntax-only, so parameter types appear as written in source rather than fully qualified; switch to a semantic model if the index needs resolved types.`
- Type normalisation drops container types too, so two nested types with the same simple name (`RpcOptions.Builder`,
  `RpcEventHub.Builder`) compare equal inside a parameter key. A one-parameter record `Equals` that the extractor
  missed would still pass as compiler-generated, and a string default value containing a comma would split a parameter
  in two. None of these occurs in the current API.
- The tool has no unit tests. The PublicAPI cross-check (every entry, both directions) and `--check` exercise it against
  the real sources on every run.
