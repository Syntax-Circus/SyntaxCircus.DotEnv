# SyntaxCircus.DotEnv

[![Build](https://github.com/Syntax-Circus/SyntaxCircus.DotEnv/actions/workflows/build.yml/badge.svg)](https://github.com/Syntax-Circus/SyntaxCircus.DotEnv/actions/workflows/build.yml)
[![NuGet](https://img.shields.io/nuget/v/SyntaxCircus.DotEnv.svg)](https://www.nuget.org/packages/SyntaxCircus.DotEnv)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE.txt)

Reusable local dotenv configuration for ASP.NET Core hosts — and a second entry point for hosts that don't build an `IConfigurationBuilder` at all.

> **No support guaranteed.** Published as-is and maintained on a best-effort basis. Issues and PRs are welcome, but there's no SLA — fork it or vendor what you need if that's not enough.

## ASP.NET Core hosts

```csharp
var builder = WebApplication.CreateBuilder(args);

if (builder.Configuration.ShouldLoadDotEnv(builder.Environment))
{
    builder.Configuration.AddSyntaxCircusDotEnvFiles(builder.Environment.ContentRootPath);
}
```

`WebApplication.CreateBuilder()` already adds the real `AddEnvironmentVariables()`/command-line
sources that need to outrank dotenv. Don't call `AddEnvironmentVariables()` again: it adds a copy
at the end of the list, which moves environment variables above command-line arguments and anything
added earlier.

The default is enabled in Development and disabled elsewhere. Set `DotEnv:Enabled` to `true` or `false` in normal host configuration to override that default.

When enabled, `.env` is loaded before `.env.local`; `.env.local` overrides it. Keys using `__` map to the normal `:` configuration path separator.

### Precedence, worked examples

From lowest to highest priority (last one wins), for the standard registration shown above:

1. `appsettings.json`
2. `appsettings.{Environment}.json`
3. User secrets that `WebApplication.CreateBuilder` registers automatically in Development
4. `.env`
5. `.env.local`
6. Real process/container environment variables (the host's unprefixed `AddEnvironmentVariables()` source)
7. Command-line arguments
8. A source you add yourself, such as a JSON file, in-memory values or user secrets

Item 8 ranks above dotenv, whether you add it before or after the dotenv call. It also ranks above
the environment variables and command-line arguments, as it would without this package. There is
one exception: see [Known limitations](#known-limitations) if you call `AddEnvironmentVariables()`
or `AddCommandLine()` yourself before the dotenv call.

> **Think before adding `AddUserSecrets<T>()`.** In Development the host already registers your
> user secrets (item 3). Calling it yourself adds a second copy at item 8, which overrides dotenv,
> **real environment variables and command-line arguments**.

> **Prefixed host variables.** Only unprefixed environment variables rank above dotenv. A dotenv key
> such as `urls` overrides the configuration value that came from `ASPNETCORE_URLS`, and the same
> applies to `DOTNET_` variables. Keep host settings like these out of `.env`.

### Changed in 0.1.6

Before 0.1.6, adding your own source (a file, in-memory values, user secrets) to a
`WebApplication` or `Host.CreateApplicationBuilder` builder **before** the dotenv call moved dotenv
to the end of the list. It then overrode that source, real environment variables and command-line
arguments. It now stays below all three. If you relied on `.env` overriding a source you add, that
source now wins. The same applies to a hand-built builder where a file follows
`AddEnvironmentVariables()` and no environment-variable or command-line source comes after the file.

Given a key `Foo` set in some combination of these sources:

| appsettings.json  | .env       | .env.local   | process env var | `configuration["Foo"]` resolves to | Why                                           |
|--------------------|------------|--------------|------------------|--------------------------------------|------------------------------------------------|
| `from-appsettings` | —          | —            | —                | `from-appsettings`                   | only source with a value                        |
| `from-appsettings` | `from-env` | —            | —                | `from-env`                           | `.env` overrides `appsettings.json`             |
| `from-appsettings` | `from-env` | `from-local` | —                | `from-local`                         | `.env.local` overrides `.env`                   |
| `from-appsettings` | `from-env` | `from-local` | `from-process`   | `from-process`                       | real process env vars always win over dotenv    |

With `hostPrefix`/`knownHostPrefixes` (see below), the same table applies to keys with no
matching prefix; a key like `MyAppApi__Foo` in a shared `.env` only participates when
`hostPrefix: "MyAppApi__"` is passed for that host.

### Project-only file discovery

The existing `AddSyntaxCircusDotEnvFiles` API searches ancestors when a file is absent
from the supplied directory. To keep configuration local to one project, opt in to
`AddSyntaxCircusProjectDotEnvFiles` instead:

```csharp
if (builder.Configuration.ShouldLoadDotEnv(builder.Environment))
{
    builder.Configuration.AddSyntaxCircusProjectDotEnvFiles(builder.Environment.ContentRootPath);
}
```

Pass an absolute project directory (relative paths are rejected). Only that directory's
`.env` and `.env.local` are loaded, in that order; either or both files may be missing.
There is no ancestor fallback. This controls file discovery; it is not a symlink security
sandbox. Key mapping, optional `hostPrefix`/`knownHostPrefixes`, and configuration precedence
are the same as the existing API. It does not mutate process environment variables.
The host still controls loading with `ShouldLoadDotEnv`; existing API defaults and
`DotEnvProcessLoader` behavior are unchanged.

### Monorepo hosts sharing one `.env` file

If several hosts in the same repo (an API, a Web app, a Worker, ...) share one `.env` file, pass a `hostPrefix` so each host only picks up its own overrides plus whatever isn't prefixed at all:

```csharp
builder.Configuration.AddSyntaxCircusDotEnvFiles(
    builder.Environment.ContentRootPath,
    hostPrefix: "MyAppApi__",
    knownHostPrefixes: ["MyAppApi__", "MyAppWeb__", "MyAppWorker__"]);
```

A key like `MyAppApi__ConnectionStrings__Default=...` only applies when `hostPrefix` is `"MyAppApi__"` (with the prefix stripped before the `__` → `:` mapping); a key like `Logging__LogLevel__Default=Information` with no matching prefix applies everywhere.

## Non-ASP.NET-Core hosts (console apps, workers)

For hosts that set up their own environment before anything reads `IConfiguration` — or that don't use `Microsoft.Extensions.Configuration` at all — call `DotEnvProcessLoader` early in `Main`, before anything reads environment variables:

```csharp
DotEnvProcessLoader.LoadFromRepositoryRoot(AppContext.BaseDirectory);
```

This walks up to the nearest `.git` directory, then sets real process environment variables from `.env` and `.env.local` (never overwriting a variable that was already set before either file loaded; `.env.local` overrides `.env`). It has no host-prefix support: every key is set exactly as written, including keys prefixed for another host.

### Precedence, worked examples

`LoadFromRepositoryRoot` never overwrites a process environment variable that existed
*before the call*; `.env.local` overwrites `.env` for anything not already set:

| process env var (before call) | .env       | .env.local   | `Environment.GetEnvironmentVariable("Foo")` after call | Why                                       |
|---------------------------------|------------|--------------|------------------------------------------------------------|----------------------------------------------|
| —                                | `from-env` | —            | `from-env`                                                  | only source with a value                      |
| —                                | `from-env` | `from-local` | `from-local`                                                | `.env.local` overrides `.env`                 |
| `original`                       | `from-env` | `from-local` | `original`                                                  | pre-existing process env var always wins      |

## Known limitations

`AddSyntaxCircusDotEnvFiles` and `AddSyntaxCircusProjectDotEnvFiles` decide where to insert dotenv
values by looking through `IConfigurationBuilder.Sources`:

1. Find the last "base" source: anything that isn't an environment-variable, command-line or
   chained source. If an environment-variable or command-line source follows it, insert before the
   first one that does.
2. Otherwise (usually because you added a source just before the call), insert before an
   environment-variable source without a prefix. Looking from the latest `appsettings.json` source
   backwards, it takes the first such source that follows one. If none does, it takes the first one
   in the list.
3. Otherwise, add dotenv at the end.

That relies on how the host builds its list, which isn't a documented contract, so it comes with
real caveats:

- A future .NET release could change the host's sources or their order, and silently change where
  dotenv values land.
- **Call the dotenv method before adding sources of your own.** If you add a source and *then* an
  environment-variable or command-line source before the dotenv call, step 1 puts dotenv just before
  that new source, and it overrides your added source. What else it overrides depends on what you
  added:
  - `AddEnvironmentVariables()`: command-line arguments too.
  - `AddCommandLine(args)`: **real environment variables** too.
  - A prefixed `AddEnvironmentVariables("MYAPP_")`: **real environment variables and command-line
    arguments** too.
- A builder with no environment-variable source after your files (`CreateEmptyBuilder`,
  `DisableDefaults`, or one you assemble yourself) may place dotenv above command-line arguments.
  If such a builder has no environment-variable source at all, but real environment values reach it
  another way, dotenv isn't kept below them.
- Some hosts, such as one given pre-filled configuration that already reads environment variables,
  have an unprefixed environment source ahead of `appsettings.json`. Step 2 looks for the source
  after `appsettings.json` by that file name. If such a host loads its settings from a differently
  named file and you add your own source first, that file can override dotenv.
- In a hand-built builder with `AddEnvironmentVariables()` followed by `AddJsonFile(...)` and
  nothing else, step 2 applies, so the JSON file overrides dotenv.
- If you're unsure for your specific host, dump the source list before and after calling
  `AddSyntaxCircusDotEnvFiles` and confirm the dotenv `MemoryConfigurationSource`(s) land where
  you expect:
  ```csharp
  Console.WriteLine(string.Join(", ", builder.Configuration.Sources.Select(s => s.GetType().Name)));
  ```

## Contributing

Issues and pull requests are welcome:
- Keep changes focused, with a clear description of the behavior change.
- Match the existing code style (see `.editorconfig`).
- Call out any breaking changes to the public API in your PR description.

## License

MIT — see [LICENSE.txt](LICENSE.txt).
