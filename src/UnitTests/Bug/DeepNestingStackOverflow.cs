namespace EFMapper.UnitTests.Bug;

// CVE-2026-32933 / GHSA-rvv3-g6hj-g44x
// A self-referential graph with no explicit depth limit must not be able to exhaust the
// thread stack. A default MaxDepth of 64 is applied when recursion is detected.
public class DeepNestingStackOverflow
{
    class Circular
    {
        public Circular Self { get; set; }
    }

    [Fact]
    public void Mapping_deeply_nested_self_referential_object_should_not_stackoverflow()
    {
        var config = new MapperConfiguration(cfg => cfg.CreateMap<Circular, Circular>());
        var mapper = config.CreateMapper();

        var root = new Circular();
        var current = root;
        for (int i = 0; i < 30_000; i++)
        {
            current.Self = new Circular();
            current = current.Self;
        }

        var result = mapper.Map<Circular>(root);
        result.ShouldNotBeNull();

        int depth = 0;
        current = result;
        while (current.Self != null)
        {
            depth++;
            current = current.Self;
        }
        depth.ShouldBeLessThanOrEqualTo(64);
    }

    [Fact]
    public void Explicit_max_depth_is_still_honored()
    {
        var mapper = new MapperConfiguration(cfg => cfg.CreateMap<Circular, Circular>().MaxDepth(10)).CreateMapper();

        var root = new Circular();
        var current = root;
        for (int i = 0; i < 1_000; i++)
        {
            current.Self = new Circular();
            current = current.Self;
        }

        var result = mapper.Map<Circular>(root);
        int depth = 0;
        current = result;
        while (current.Self != null)
        {
            depth++;
            current = current.Self;
        }
        depth.ShouldBe(9);
    }

    [Fact]
    public void AssertConfigurationIsValid_does_not_detect_deep_nesting_vulnerability()
    {
        var config = new MapperConfiguration(cfg => cfg.CreateMap<Circular, Circular>());
        config.AssertConfigurationIsValid();
    }
}
