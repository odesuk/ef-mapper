using System.Collections;
using System.Reflection;
using EFMapper.Internal;

namespace EFMapper.UnitTests.Bug;

// The maps of an open generic map are created on first use, possibly by several threads and in any order
public class RuntimeMapLockTests
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    public class P<T> { public Q<T> Next { get; set; } }
    public class Q<T> { public R<T> Next { get; set; } }
    public class R<T> { public P<T> Next { get; set; } }
    public class PDto<T> { public QDto<T> Next { get; set; } }
    public class QDto<T> { public RDto<T> Next { get; set; } }
    public class RDto<T> { public PDto<T> Next { get; set; } }

    public class A<T> { public B<T> Next { get; set; } }
    public class B<T> { public A<T> Next { get; set; } }
    public class ADto<T> { public BDto<T> Next { get; set; } }
    public class BDto<T> { public ADto<T> Next { get; set; } }

    public class Bad<T> { public T Value { get; set; } }
    public class BadDto<T> { public BadDto(T other) { } }

    public class Item { public int Id { get; set; } }
    public class ItemDto { public int Id { get; set; } }
    public class Parent { public List<Item> Items { get; set; } }
    public class ParentDto { public List<ItemDto> Items { get; set; } }

    static void RunTogether(params Action[] actions)
    {
        using var start = new ManualResetEventSlim();
        Exception error = null;
        var threads = Array.ConvertAll(actions, action => new Thread(() =>
        {
            start.Wait();
            try
            {
                action();
            }
            catch (Exception e)
            {
                error = e;
            }
        }) { IsBackground = true });
        Array.ForEach(threads, t => t.Start());
        start.Set();
        var end = DateTime.UtcNow + Timeout;
        foreach (var thread in threads)
        {
            var left = end - DateTime.UtcNow;
            thread.Join(left > TimeSpan.Zero ? left : TimeSpan.Zero).ShouldBeTrue("a thread hangs");
        }
        error.ShouldBeNull();
    }

    static int Levels(object level, Type type)
    {
        int levels = 0;
        for (; level != null; level = level.GetType().GetProperty("Next").GetValue(level))
        {
            levels += level.GetType() == type ? 1 : 0;
        }
        return levels;
    }

    [Fact]
    public void Two_open_generic_maps_of_a_cycle_can_start_on_several_threads()
    {
        A<int> source = null;
        for (int i = 0; i < 100; i++)
        {
            source = new() { Next = new() { Next = source } };
        }
        for (int round = 0; round < 20; round++)
        {
            var mapper = new MapperConfiguration(c =>
            {
                c.CreateMap(typeof(A<>), typeof(ADto<>));
                c.CreateMap(typeof(B<>), typeof(BDto<>));
            }).CreateMapper();
            RunTogether([.. Enumerable.Range(0, 16).Select(i => i % 2 == 0
                ? (Action)(() => Levels(mapper.Map<ADto<int>>(source), typeof(ADto<int>)).ShouldBe(64))
                : () => Levels(mapper.Map<BDto<int>>(source.Next), typeof(BDto<int>)).ShouldBe(64))]);
        }
    }

    [Fact]
    public void Three_open_generic_maps_of_a_cycle_can_start_on_several_threads()
    {
        P<int> source = null;
        for (int i = 0; i < 100; i++)
        {
            source = new() { Next = new() { Next = new() { Next = source } } };
        }
        for (int round = 0; round < 20; round++)
        {
            var mapper = new MapperConfiguration(c =>
            {
                c.CreateMap(typeof(P<>), typeof(PDto<>));
                c.CreateMap(typeof(Q<>), typeof(QDto<>));
                c.CreateMap(typeof(R<>), typeof(RDto<>));
            }).CreateMapper();
            RunTogether(
                () => Levels(mapper.Map<PDto<int>>(source), typeof(PDto<int>)).ShouldBe(64),
                () => Levels(mapper.Map<QDto<int>>(source.Next), typeof(QDto<int>)).ShouldBe(64),
                () => Levels(mapper.Map<RDto<int>>(source.Next.Next), typeof(RDto<int>)).ShouldBe(64));
        }
    }

    [Fact]
    public void A_lock_on_the_configuration_does_not_block_new_runtime_maps()
    {
        for (int round = 0; round < 3; round++)
        {
            var configuration = new MapperConfiguration(c =>
            {
                c.CreateMap(typeof(A<>), typeof(ADto<>));
                c.CreateMap(typeof(B<>), typeof(BDto<>));
            });
            var mapper = configuration.CreateMapper();
            using var held = new ManualResetEventSlim();
            Action Other(Action map) => () =>
            {
                held.Wait(Timeout);
                map();
            };
            RunTogether(
                () =>
                {
                    lock (configuration)
                    {
                        held.Set();
                        // lets the others reach the maps first, so that a shared lock deadlocks
                        Thread.Sleep(500);
                        mapper.Map<ADto<int>>(new A<int>()).ShouldNotBeNull();
                    }
                },
                Other(() => mapper.Map<ADto<string>>(new A<string>()).ShouldNotBeNull()),
                Other(() => mapper.Map<ADto<int>>(new A<int>()).ShouldNotBeNull()));
        }
    }

    static MapperConfiguration ListConfiguration() => new(c =>
    {
        c.CreateMap<Item, ItemDto>();
        c.CreateMap<Parent, ParentDto>();
    });

    [Fact]
    public void CompileMappings_keeps_the_result_of_a_null_list()
    {
        var configuration = ListConfiguration();
        configuration.CompileMappings();
        var existing = new List<ItemDto> { new() };
        var result = configuration.CreateMapper().Map<List<Item>, List<ItemDto>>(null, existing);
        result.ShouldNotBeSameAs(existing);
        result.ShouldBeEmpty();
        existing.Count.ShouldBe(1);
    }

    [Fact]
    public void CompileMappings_compiles_every_pair()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var configuration = ListConfiguration();
        configuration.CompileMappings();
        var pairs = (Dictionary<TypePair, TypeMap>)typeof(MapperConfiguration).GetField("_resolvedMaps", flags).GetValue(configuration);
        pairs.Values.ShouldContain((TypeMap)null);
        var plans = typeof(MapperConfiguration).GetField("_executionPlans", flags).GetValue(configuration);
        ((ICollection)plans.GetType().GetField("_dictionary", flags).GetValue(plans)).Count.ShouldBe(pairs.Count);
    }

    [Fact]
    public void CompileMappings_throws_the_first_failure_in_the_order_of_the_maps()
    {
        var configuration = new MapperConfiguration(c =>
        {
            c.CreateMap<Parent, ParentDto>();
            c.CreateProjection<Parent, ItemDto>();
            c.CreateMap<Item, ItemDto>();
            c.CreateProjection<Item, ParentDto>();
        });
        for (int i = 0; i < 2; i++)
        {
            Should.Throw<EFMapperConfigurationException>(configuration.CompileMappings).InnerException.Message.Contains(nameof(Parent) + " to ").ShouldBeTrue();
        }
    }

    [Fact]
    public void A_runtime_map_that_fails_does_not_block_the_others()
    {
        var mapper = new MapperConfiguration(c =>
        {
            c.CreateMap(typeof(Bad<>), typeof(BadDto<>));
            c.CreateMap(typeof(A<>), typeof(ADto<>));
            c.CreateMap(typeof(B<>), typeof(BDto<>));
        }).CreateMapper();
        for (int i = 0; i < 2; i++)
        {
            Should.Throw<Exception>(() => mapper.Map<BadDto<int>>(new Bad<int>()));
        }
        RunTogether(() => mapper.Map<ADto<int>>(new A<int>()).ShouldNotBeNull());
    }
}
