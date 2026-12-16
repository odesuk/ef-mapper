using System.Collections.Concurrent;

namespace EFMapper.UnitTests.Bug;

// Pins the exact trip depth of the depth guard (CVE-2026-32933, CVE-2026-128081, CVE-2026-128082).
// The older tests assert only "<= 64", so a counter change that trips earlier would pass them.
// "Levels" counts mapped objects of one chain, with the root as level 1.
public class ExactDepthLimits
{
    public class Circular
    {
        public Circular Self { get; set; }
    }

    public class CtorNode
    {
        public CtorNode(CtorNode next) => Next = next;
        public CtorNode Next { get; set; }
    }

    public class Base
    {
        public Base Next { get; set; }
    }

    public class Leaf : Base
    {
    }

    public class BaseDto
    {
        public BaseDto Next { get; set; }
    }

    public class LeafDto : BaseDto
    {
    }

    public struct ValueSource
    {
        public ValueInner Value { get; set; }
    }

    public class ValueInner
    {
        public ValueSource Parent { get; set; }
    }

    public struct ValueDestination
    {
        public ValueInnerDto Value { get; set; }
    }

    public class ValueInnerDto
    {
        public ValueDestination Parent { get; set; }
    }

    public class Poisoned
    {
        public Poisoned Next { get; set; }
        public Poisoned Poison { get; set; }
        public bool Throw { get; set; }
    }

    public class PoisonedDto
    {
        public PoisonedDto Next { get; set; }
    }

    public class Fork
    {
        public Fork Left { get; set; }
        public Fork Right { get; set; }
    }

    public class A
    {
        public B B { get; set; }
    }

    public class B
    {
        public A A { get; set; }
    }

    public class ADto
    {
        public BDto B { get; set; }
    }

    public class BDto
    {
        public ADto A { get; set; }
    }

    public class Tree
    {
        public List<Tree> Children { get; set; }
    }

    public class TreeDto
    {
        public List<TreeDto> Children { get; set; }
    }

    static int Levels<T>(T node, Func<T, T> next) where T : class
    {
        int levels = 0;
        while (node != null)
        {
            levels++;
            node = next(node);
        }
        return levels;
    }

    static Circular CircularChain(int length)
    {
        var root = new Circular();
        var current = root;
        for (int i = 1; i < length; i++)
        {
            current.Self = new Circular();
            current = current.Self;
        }
        return root;
    }

    static CtorNode CtorChain(int length)
    {
        var node = new CtorNode(null);
        for (int i = 1; i < length; i++)
        {
            node = new CtorNode(node);
        }
        return node;
    }

    static Base BaseChain(int length, Func<int, Base> create)
    {
        var root = create(0);
        var current = root;
        for (int i = 1; i < length; i++)
        {
            current.Next = create(i);
            current = current.Next;
        }
        return root;
    }

    // a. default limit 64: a self-referential property, a constructor parameter and a derived map

    [Fact]
    public void Default_limit_maps_exactly_64_levels_through_a_property()
    {
        var mapper = new MapperConfiguration(cfg => cfg.CreateMap<Circular, Circular>()).CreateMapper();
        Levels(mapper.Map<Circular>(CircularChain(200)), n => n.Self).ShouldBe(64);
    }

    [Fact]
    public void Default_limit_maps_exactly_64_levels_through_a_constructor_parameter()
    {
        var mapper = new MapperConfiguration(cfg => cfg.CreateMap<CtorNode, CtorNode>()).CreateMapper();
        Levels(mapper.Map<CtorNode>(CtorChain(200)), n => n.Next).ShouldBe(64);
    }

    [Fact]
    public void Default_limit_maps_exactly_64_levels_through_a_derived_map()
    {
        var mapper = new MapperConfiguration(cfg =>
        {
            cfg.CreateMap<Base, BaseDto>().Include<Leaf, LeafDto>();
            cfg.CreateMap<Leaf, LeafDto>();
        }).CreateMapper();
        var result = mapper.Map<BaseDto>(BaseChain(200, _ => new Leaf()));
        result.ShouldBeOfType<LeafDto>();
        Levels(result, n => n.Next).ShouldBe(64);
    }

    // b. default limit 10 for a cycle that involves a value type

    [Fact]
    public void Default_limit_maps_exactly_10_levels_of_a_cycle_through_a_value_type()
    {
        var mapper = new MapperConfiguration(cfg =>
        {
            cfg.CreateMap<ValueSource, ValueDestination>();
            cfg.CreateMap<ValueInner, ValueInnerDto>();
        }).CreateMapper();
        var source = new ValueSource();
        for (int i = 0; i < 100; i++)
        {
            source = new ValueSource { Value = new ValueInner { Parent = source } };
        }
        // A mapped struct has a non-null Value; the struct at the limit is default.
        int levels = 0;
        var destination = mapper.Map<ValueDestination>(source);
        while (destination.Value != null)
        {
            levels++;
            destination = destination.Value.Parent;
        }
        levels.ShouldBe(10);
    }

    // c. a mixed Base/Leaf chain with an explicit limit: the counter key is the type pair

    [Fact]
    public void Explicit_limit_counts_each_type_pair_of_a_mixed_base_and_leaf_chain()
    {
        var mapper = new MapperConfiguration(cfg =>
        {
            cfg.CreateMap<Base, BaseDto>().MaxDepth(10).Include<Leaf, LeafDto>();
            cfg.CreateMap<Leaf, LeafDto>();
        }).CreateMapper();
        var result = mapper.Map<BaseDto>(BaseChain(200, i => i % 2 == 0 ? new Leaf() : new Base()));
        // 10 Leaf levels plus 10 Base levels: the Base map does not count objects that a derived map maps.
        Levels(result, n => n.Next).ShouldBe(20);
    }

    // d. user code swallows a nested mapping exception: the decrement runs in a finally, so the counter is restored

    static MapperConfiguration PoisonConfiguration() => new(cfg => cfg.CreateMap<Poisoned, PoisonedDto>().MaxDepth(10)
        .BeforeMap((src, dest, ctx) =>
        {
            if (src.Throw)
            {
                throw new InvalidOperationException("poison");
            }
            if (src.Poison != null)
            {
                try
                {
                    ctx.Mapper.Map<PoisonedDto>(src.Poison);
                }
                catch (Exception)
                {
                }
            }
        }));

    static Poisoned PoisonedChain(int length, bool poison)
    {
        var root = new Poisoned { Poison = poison ? new Poisoned { Throw = true } : null };
        var current = root;
        for (int i = 1; i < length; i++)
        {
            current.Next = new Poisoned { Poison = poison ? new Poisoned { Throw = true } : null };
            current = current.Next;
        }
        return root;
    }

    [Fact]
    public void Without_a_swallowed_exception_the_poisoned_map_maps_exactly_10_levels()
    {
        var mapper = PoisonConfiguration().CreateMapper();
        Levels(mapper.Map<PoisonedDto>(PoisonedChain(100, poison: false), o => { }), n => n.Next).ShouldBe(10);
    }

    [Fact]
    public void A_swallowed_nested_exception_restores_the_counter_so_the_poisoned_map_still_maps_exactly_10_levels()
    {
        // Each level swallows one failed nested map; its decrement runs in a finally.
        var mapper = PoisonConfiguration().CreateMapper();
        Levels(mapper.Map<PoisonedDto>(PoisonedChain(100, poison: true), o => { }), n => n.Next).ShouldBe(10);
    }

    // d2. a PreserveReferences cache hit on the path must not touch the counter (CVE-2026-32933)

    public class BackRef
    {
        public BackRef Next { get; set; }
        public BackRef Parent { get; set; }
    }

    public class BackRefDto
    {
        public BackRefDto Next { get; set; }
        public BackRefDto Parent { get; set; }
    }

    [Fact]
    public void A_preserve_references_cache_hit_on_the_path_does_not_change_the_trip_depth()
    {
        var mapper = new MapperConfiguration(cfg => cfg.CreateMap<BackRef, BackRefDto>().MaxDepth(5).PreserveReferences()).CreateMapper();
        var root = new BackRef();
        var current = root;
        for (int i = 1; i < 100; i++)
        {
            current.Next = new BackRef { Parent = current };
            current = current.Next;
        }
        var result = mapper.Map<BackRefDto>(root);
        Levels(result, n => n.Next).ShouldBe(5);
        // Each Parent is a cache hit that returns the destination already mapped for that source.
        result.Next.Parent.ShouldBeSameAs(result);
    }

    // Parent is declared before Next and Other, so each level's cache hit happens before the deeper descent.
    public class BackRefFirst
    {
        public BackRefFirst Parent { get; set; }
        public BackRefFirst Next { get; set; }
        public BackRefFirst Other { get; set; }
    }

    public class BackRefFirstDto
    {
        public BackRefFirstDto Parent { get; set; }
        public BackRefFirstDto Next { get; set; }
        public BackRefFirstDto Other { get; set; }
    }

    [Fact]
    public void A_preserve_references_cache_hit_before_the_descent_does_not_change_the_trip_depth()
    {
        var mapper = new MapperConfiguration(cfg => cfg.CreateMap<BackRefFirst, BackRefFirstDto>().MaxDepth(5).PreserveReferences()).CreateMapper();
        var root = new BackRefFirst();
        BackRefFirst next = root, other = root;
        for (int i = 1; i < 100; i++)
        {
            next.Next = new BackRefFirst { Parent = next };
            next = next.Next;
            other.Other = new BackRefFirst { Parent = other };
            other = other.Other;
        }
        var result = mapper.Map<BackRefFirstDto>(root);
        // Both subtrees are mapped after cache hits: a hit that decrements makes a chain too deep,
        // a hit that increments makes it too shallow, so each chain must have exactly MaxDepth levels.
        Levels(result, n => n.Next).ShouldBe(5);
        Levels(result, n => n.Other).ShouldBe(5);
        result.Next.Parent.ShouldBeSameAs(result);
        result.Next.Next.Parent.ShouldBeSameAs(result.Next);
        result.Other.Parent.ShouldBeSameAs(result);
        result.Other.Other.Parent.ShouldBeSameAs(result.Other);
    }

    // e. two sibling subtrees of one type pair in one Map call both reach the full depth

    [Fact]
    public void Sibling_subtrees_of_the_same_pair_both_reach_the_full_depth()
    {
        var mapper = new MapperConfiguration(cfg => cfg.CreateMap<Fork, Fork>().MaxDepth(10)).CreateMapper();
        var root = new Fork { Left = new Fork(), Right = new Fork() };
        Fork left = root.Left, right = root.Right;
        for (int i = 0; i < 50; i++)
        {
            left.Left = new Fork();
            left = left.Left;
            right.Right = new Fork();
            right = right.Right;
        }
        var result = mapper.Map<Fork>(root);
        Levels(result, n => n.Left).ShouldBe(10);
        Levels(result, n => n.Right).ShouldBe(10);
    }

    // f. an interleaved A -> B -> A cycle with an explicit limit on both maps

    [Fact]
    public void Interleaved_cycle_trips_at_the_exact_depth()
    {
        var mapper = new MapperConfiguration(cfg =>
        {
            cfg.CreateMap<A, ADto>().MaxDepth(5);
            cfg.CreateMap<B, BDto>().MaxDepth(5);
        }).CreateMapper();
        var root = new A();
        var current = root;
        for (int i = 0; i < 100; i++)
        {
            current.B = new B();
            current.B.A = new A();
            current = current.B.A;
        }
        var result = mapper.Map<ADto>(root);
        int aLevels = 0, bLevels = 0;
        for (var a = result; a != null; a = a.B?.A)
        {
            aLevels++;
            if (a.B != null)
            {
                bLevels++;
            }
        }
        (aLevels, bLevels).ShouldBe((5, 5));
    }

    // g. many parallel Map calls without options on one mapper

    [Fact]
    public void Parallel_maps_without_options_all_get_the_exact_default_depth()
    {
        var mapper = new MapperConfiguration(cfg => cfg.CreateMap<Circular, Circular>()).CreateMapper();
        var source = CircularChain(200);
        var results = new ConcurrentBag<int>();
        Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 16 },
            _ => results.Add(Levels(mapper.Map<Circular>(source), n => n.Self)));
        results.Count.ShouldBe(400);
        results.Distinct().ShouldBe([64]);
    }

    // h. a self-referential collection member with the default limit

    [Fact]
    public void Default_limit_maps_exactly_64_levels_through_a_collection_member()
    {
        var mapper = new MapperConfiguration(cfg => cfg.CreateMap<Tree, TreeDto>()).CreateMapper();
        var root = new Tree { Children = [] };
        var current = root;
        for (int i = 1; i < 200; i++)
        {
            var child = new Tree { Children = [] };
            current.Children.Add(child);
            current = child;
        }
        var result = mapper.Map<TreeDto>(root);
        int levels = 0;
        var last = result;
        for (var node = result; node != null; node = node.Children?.SingleOrDefault())
        {
            levels++;
            last = node;
        }
        levels.ShouldBe(64);
        // The collection check uses the owning map and does not count: the last level has an empty list, not null.
        last.Children.ShouldNotBeNull();
        last.Children.ShouldBeEmpty();
    }
}
