# Configuration

Create a `MapperConfiguration` instance and initialize configuration via the constructor:

```c#
var config = new MapperConfiguration(cfg => {
    cfg.CreateMap<Foo, Bar>();
    cfg.AddProfile<FooProfile>();
});
```

The `MapperConfiguration` instance can be stored statically, in a static field or in a dependency injection container. Once created it cannot be changed/modified.

```c#
var configuration = new MapperConfiguration(cfg => {
    cfg.CreateMap<Foo, Bar>();
    cfg.AddProfile<FooProfile>();
});
```
Starting with 9.0, the static API is no longer available.

## Profile Instances

A good way to organize your mapping configurations is with profiles.
Create classes that inherit from `Profile` and put the configuration in the constructor:
```c#
// This is the approach starting with version 5
public class OrganizationProfile : Profile
{
	public OrganizationProfile()
	{
		CreateMap<Foo, FooDto>();
		// Use CreateMap... Etc.. here (Profile methods are the same as configuration methods)
	}
}

// How it was done in 4.x - as of 5.0 this is obsolete:
// public class OrganizationProfile : Profile
// {
//     protected override void Configure()
//     {
//         CreateMap<Foo, FooDto>();
//     }
// }
```

In earlier versions the `Configure` method was used instead of a constructor.
As of version 5, `Configure()` is obsolete. It will be removed in 6.0.

Configuration inside a profile only applies to maps inside the profile. Configuration applied to the root configuration applies to *all* maps created.

### Assembly Scanning for auto configuration

Profiles can be added to the main mapper configuration in a number of ways, either directly:

```
cfg.AddProfile<OrganizationProfile>();
cfg.AddProfile(new OrganizationProfile());
```

or by automatically scanning for profiles:

```c#
// Scan for all profiles in an assembly
// ... using instance approach:
var config = new MapperConfiguration(cfg => {
    cfg.AddMaps(myAssembly);
});
var configuration = new MapperConfiguration(cfg => cfg.AddMaps(myAssembly));

// Can also use assembly names:
var configuration = new MapperConfiguration(cfg =>
    cfg.AddMaps(new [] {
        "Foo.UI",
        "Foo.Core"
    });
);

// Or marker types for assemblies:
var configuration = new MapperConfiguration(cfg =>
    cfg.AddMaps(new [] {
        typeof(HomeController),
        typeof(Entity)
    });
);
```

EFMapper will scan the designated assemblies for classes inheriting from Profile and add them to the configuration.

## Naming Conventions

You can set the source and destination naming conventions

```c#
var configuration = new MapperConfiguration(cfg => {
  cfg.SourceMemberNamingConvention = LowerUnderscoreNamingConvention.Instance;
  cfg.DestinationMemberNamingConvention = PascalCaseNamingConvention.Instance;
});
```

This will map the following properties to each other:
`  property_name -> PropertyName `

You can also set this per profile

```c#
public class OrganizationProfile : Profile
{
  public OrganizationProfile()
  {
    SourceMemberNamingConvention = LowerUnderscoreNamingConvention.Instance;
    DestinationMemberNamingConvention = PascalCaseNamingConvention.Instance;
    //Put your CreateMap... Etc.. here
  }
}
```
If you don't need a naming convention, you can use the `ExactMatchNamingConvention`.

## Replacing characters

You can also replace individual characters or entire words in source members during member name matching:

```c#
public class Source
{
    public int Value { get; set; }
    public int Ävíator { get; set; }
    public int SubAirlinaFlight { get; set; }
}
public class Destination
{
    public int Value { get; set; }
    public int Aviator { get; set; }
    public int SubAirlineFlight { get; set; }
}
```

We want to replace the individual characters, and perhaps translate a word:

```c#
var configuration = new MapperConfiguration(c =>
{
    c.ReplaceMemberName("Ä", "A");
    c.ReplaceMemberName("í", "i");
    c.ReplaceMemberName("Airlina", "Airline");
});
```

## Recognizing pre/postfixes

Sometimes your source/destination properties will have common pre/postfixes that cause you to have to do a bunch of custom member mappings because the names don't match up. To address this, you can recognize pre/postfixes:

```c#
public class Source {
    public int frmValue { get; set; }
    public int frmValue2 { get; set; }
}
public class Dest {
    public int Value { get; set; }
    public int Value2 { get; set; }
}
var configuration = new MapperConfiguration(cfg => {
    cfg.RecognizePrefixes("frm");
    cfg.CreateMap<Source, Dest>();
});
configuration.AssertConfigurationIsValid();
```

By default EFMapper recognizes the prefix "Get", if you need to clear the prefix:

```c#
var configuration = new MapperConfiguration(cfg => {
    cfg.ClearPrefixes();
    cfg.RecognizePrefixes("tmp");
});
```

## Global property/field filtering

By default, EFMapper tries to map every public property/field. You can filter out properties/fields with the property/field filters:

```c#
var configuration = new MapperConfiguration(cfg =>
{
	// don't map any fields
	cfg.ShouldMapField = fi => false;

	// map properties with a public or private getter
	cfg.ShouldMapProperty = pi =>
		pi.GetMethod != null && (pi.GetMethod.IsPublic || pi.GetMethod.IsPrivate);
});
```

## Configuring visibility

By default, EFMapper only recognizes public members. It can map to private setters, but will skip internal/private methods and properties if the entire property is private/internal. To instruct EFMapper to recognize members with other visibilities, override the default filters ShouldMapField and/or ShouldMapProperty :

```c#
var configuration = new MapperConfiguration(cfg =>
{
    // map properties with public or internal getters
    cfg.ShouldMapProperty = p => p.GetMethod.IsPublic || p.GetMethod.IsAssembly;
    cfg.CreateMap<Source, Destination>();
});
```

Map configurations will now recognize internal/private members.

## Configuration compilation

Because expression compilation can be a bit resource intensive, EFMapper lazily compiles the type map plans on first map. However, this behavior is not always desirable, so you can tell EFMapper to compile its mappings directly:

```c#
var configuration = new MapperConfiguration(cfg => {});
configuration.CompileMappings();
```

For a few hundred mappings, this may take a couple of seconds. If it's a lot more than that, you probably have some really big execution plans.

`CompileMappings` uses several threads. Configuration callbacks and custom object mappers must not call a mapper that uses the same configuration, because this can block.

### Long compilation times

Compilation times increase with the size of the execution plan and that depends on the number of properties and their complexity. Ideally, you would fix your model so you have many small DTOs, each for a particular use case. But you can also decrease the size of the execution plan without changing your classes.

You can set `MapAtRuntime` per member or `MaxExecutionPlanDepth` globally (the default is one, set it to zero).

These will reduce the size of the execution plan by replacing the execution plan for a child object with a method call. The compilation will be faster, but the mapping itself might be slower. Search the repo for more details and use a profiler to better understand the effect.
Avoiding `PreserveReferences` and `MaxDepth` also helps.

## Circular and self-referential types

When EFMapper detects a self-referential type map (`CreateMap<Node, Node>()` where `Node` has a
`Node` property), it enables `PreserveReferences` to avoid re-mapping the same instance, and
applies a default `MaxDepth` of **64** to prevent a denial-of-service condition from deeply nested
object graphs (CVE-2026-32933).

If your graphs legitimately exceed 64 levels, raise the limit explicitly:

```c#
cfg.CreateMap<Node, Node>().MaxDepth(128);
```

To disable the depth limit entirely and rely on object-identity caching, call
`.PreserveReferences()` explicitly.

`MaxDepth` also applies to derived type maps. A map that uses `Include` or `IncludeBase` inherits
the base map's `MaxDepth` unless it sets its own, and the depth is counted before the destination
is constructed, so constructor parameters and positional records are bounded too
(CVE-2026-128081, CVE-2026-128082).

Some recursion is not limited by `MaxDepth`, because no type map of the source graph tracks it:
dictionary and dynamic sources, members typed as `object` or an interface, a recursive type
converter, and maps with an explicit `PreserveReferences()`. When such a mapping nests deep enough
to run out of stack, EFMapper throws a catchable `InsufficientExecutionStackException` instead of
letting a `StackOverflowException` end the process.