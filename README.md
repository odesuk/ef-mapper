# EFMapper

A convention-based object-to-object mapper for .NET, hardened against recursion-based
denial-of-service. EFMapper keeps the familiar AutoMapper 13.x API and call sites, so it can
replace AutoMapper in existing applications with a package swap and a namespace change.

## Why this fork exists

AutoMapper had three High-severity advisories for uncontrolled recursion (CWE-674). A deeply
nested object graph could exhaust the thread stack and throw an uncatchable
`StackOverflowException`, terminating the whole process:

| Advisory | CVE | What was wrong | Fix in EFMapper |
| --- | --- | --- | --- |
| GHSA-rvv3-g6hj-g44x | CVE-2026-32933 | No default depth limit for self-referential maps | A default `MaxDepth` of **64** is applied when recursion is detected |
| GHSA-gpwp-5797-mjff | CVE-2026-128081 | `MaxDepth` bypassed by derived maps, `object`/interface members, dictionary/dynamic sources and recursive type converters | Derived maps inherit `MaxDepth`; every runtime map call checks the stack and throws a catchable `InsufficientExecutionStackException` |
| GHSA-6vhm-j9h7-f9gh | CVE-2026-128082 | Depth counted after the destination was constructed, so constructor parameters / positional records recursed without bound | Depth is counted **before** the destination is created |

These are defense-in-depth measures. Keep validating and bounding input depth at your
application boundary as well.

## Install

```
dotnet add package EFMapper
```

The NuGet package ID is `EFMapper`; the assembly and namespace are `EFMapper`.

## Getting started

Configure the types to map at startup:

```csharp
using EFMapper;

var configuration = new MapperConfiguration(cfg =>
{
    cfg.CreateMap<Foo, FooDto>();
    cfg.CreateMap<Bar, BarDto>();
});

// Only during development; remove before release.
#if DEBUG
configuration.AssertConfigurationIsValid();
#endif

// Or register with DI and resolve IMapper.
var mapper = configuration.CreateMapper();
```

Then map:

```csharp
var fooDto = mapper.Map<FooDto>(foo);
var barDto = mapper.Map<BarDto>(bar);
```

## Recursion and depth limits

When EFMapper detects a self-referential type map it enables `PreserveReferences` and applies a
default `MaxDepth` of 64 (the same default as `System.Text.Json` and `Newtonsoft.Json`).

If your graphs legitimately go deeper, raise the limit explicitly:

```csharp
cfg.CreateMap<Node, NodeDto>().MaxDepth(128);
```

Constructor parameters and positional records honor the same limit. Recursion that cannot be
bounded by the type graph (dictionary/dynamic sources, `object`/interface members, recursive
type converters) fails with a catchable `InsufficientExecutionStackException` instead of
overflowing the stack.

## Migrating from AutoMapper

1. Replace the package reference `AutoMapper` with `EFMapper`.
2. Replace `using AutoMapper;` with `using EFMapper;`.

The public types (`IMapper`, `MapperConfiguration`, `Profile`, `ProjectTo`, the configuration
expressions) keep their names and signatures.

## Upgrading from 1.x

Version 2.0 makes many maps faster and keeps the public API of 1.0.1. Some behavior can differ. Read the
[2.0 Upgrade Guide](https://github.com/odesuk/ef-mapper/blob/main/docs/source/2.0-Upgrade-Guide.md)
before you change the version.

## Compatibility

- Target framework: `net10.0` (usable from .NET 10 and later; tested on .NET 10 and .NET 11).
- API surface is kept aligned with AutoMapper 13.x.

## License

MIT. This project is a fork of [AutoMapper](https://github.com/LuckyPennySoftware/AutoMapper),
copyright (c) 2010 Jimmy Bogard, and retains the original MIT notice. See `LICENSE.txt`.
