# Guides

Guides for developers who build on EccentricWare.Web3.RPC or need to understand how it works. The package README (`src/EccentricWare.Web3.RPC/README.md`) holds the consumer contract, and [../design-spec.md](../design-spec.md) is the governing specification (`§` references in the guides and in code point to it).

| Order | Guide | Purpose |
| --- | --- | --- |
| 1 | [architecture.md](architecture.md) | Components, data flow and how the request side fits together. |
| 2 | [memory-and-lifetime.md](memory-and-lifetime.md) | Pools, buffers, envelopes and who owns what until `Dispose`. |
| 3 | [parsing.md](parsing.md) | Ingest, tokeniser and request walk, and how failures stay fail-closed. |
| 4 | [configuration.md](configuration.md) | Options, limits, profiles and dialects. |
| 5 | [errors-and-writers.md](errors-and-writers.md) | Parse statuses, error mapping and the rejection writers. |
| 6 | [events.md](events.md) | The event hub, sinks, catalogue and rate limiting. |
| 7 | [proxy-guide.md](proxy-guide.md) | Using 0.1.0 as a firewall front end for a node. |

For the public symbols with their files and lines, see [../tools/public-api-index.tsv](../tools/public-api-index.tsv). Contributors and maintainers: see [../maintenance.md](../maintenance.md) and [../maintenance/development.md](../maintenance/development.md) (build, test, fuzzing, benchmarks, CI, release). The old `development.md` in this folder is a pointer to them.

## Reading order

- New to the code: read 1 to 3 in order, then the guide for the area you change.
- Changing behaviour: read [../maintenance/development.md](../maintenance/development.md) before you open a pull request, in particular "Changing behaviour safely".
- Building on the library: configuration, errors-and-writers, then proxy-guide.
