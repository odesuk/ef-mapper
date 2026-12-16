namespace EFMapper.UnitTests.Bug;

public class FaultedPlanIsCached
{
    public class Source { public int Value { get; set; } }

    public class Destination { public int Value { get; set; } }

    [Fact]
    public void Second_map_throws_the_same_exception_as_the_first()
    {
        var config = new MapperConfiguration(cfg => cfg.CreateProjection<Source, Destination>());
        var mapper = config.CreateMapper();

        var first = Should.Throw<Exception>(() => mapper.Map<Source, Destination>(new Source()));
        var second = Should.Throw<Exception>(() => mapper.Map<Source, Destination>(new Source()));

        ReferenceEquals(first, second).ShouldBeTrue();
    }
}
