# Documentation

Documentation for EccentricWare.Web3.RPC. Start with the repository [README](../README.md) for what the library does and how to use it.

## User guides

For developers who build on the library. The package README (`src/EccentricWare.Web3.RPC/README.md`) holds the consumer contract.

- [guide/README.md](guide/README.md): reading order for the guides.
- [guide/architecture.md](guide/architecture.md): components, data flow and the phase roadmap.
- [guide/memory-and-lifetime.md](guide/memory-and-lifetime.md): pools, buffers, envelopes and who owns what until `Dispose`.
- [guide/parsing.md](guide/parsing.md): ingest, tokeniser and request walk, and how failures stay fail-closed.
- [guide/configuration.md](guide/configuration.md): options, limits, profiles and dialects.
- [guide/errors-and-writers.md](guide/errors-and-writers.md): parse statuses, error mapping and the rejection writers.
- [guide/events.md](guide/events.md): the event hub, sinks, catalogue and rate limiting.
- [guide/proxy-guide.md](guide/proxy-guide.md): using the library as a firewall front end for a node.

## Maintenance and agents

For people and LLM agents who change the repository.

- [design-spec.md](design-spec.md): the governing design specification. `§` references in code and comments point to its sections.
- [implementation-context.md](implementation-context.md): current status, phase plan, decisions in force, pending work and risks.
- [maintenance.md](maintenance.md): requirements, build and test, projects, code map, benchmarks, scripts, CI and releasing.
- [maintenance/development.md](maintenance/development.md): toolchain, test layout and conventions, allocation tests, fuzzing, benchmark classes, contribution rules and how to change behaviour safely.
- [benchmarks/baseline-pools/README.md](benchmarks/baseline-pools/README.md): the pool benchmark baseline (BenchmarkDotNet reports and the comparison with the previous commit).
- [benchmarks/p1-results.md](benchmarks/p1-results.md): the P1 verification run against the spec §18 targets.
- [tools/README.md](tools/README.md): the `ApiIndex` tool, with [tools/public-api-index.tsv](tools/public-api-index.tsv) (every public symbol with file and line) and [tools/api-descriptions.txt](tools/api-descriptions.txt) (its hand-written descriptions).
