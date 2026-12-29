using System.Reflection;
using EFMapper.Internal;

namespace EFMapper.UnitTests.Bug;

// MaxDepth keeps one counter for each type pair and context. These tests pin the exact numbers.
public class DepthCounterTests
{
    public class A { public B Next { get; set; } }
    public class B { public A Next { get; set; } }
    public class ADto { public BDto Next { get; set; } }
    public class BDto { public ADto Next { get; set; } }

    public class X { public Y Next { get; set; } }
    public class Y { public Z Next { get; set; } }
    public class Z { public X Next { get; set; } }
    public class XDto { public YDto Next { get; set; } }
    public class YDto { public ZDto Next { get; set; } }
    public class ZDto { public XDto Next { get; set; } }

    public class Node
    {
        public bool Fail;
        public Node Next { get; set; }
        public int Value => Fail ? throw new NotSupportedException() : 1;
    }

    public class NodeDto
    {
        public NodeDto Next { get; set; }
        public int Value { get; set; }
    }

    public class Outer { }
    public class OuterDto { public List<int> Levels { get; set; } }

    static Node Chain(int length, bool failAtEnd = false)
    {
        var node = new Node { Fail = failAtEnd };
        for (int i = 1; i < length; i++)
        {
            node = new Node { Next = node };
        }
        return node;
    }

    static int Levels(NodeDto node)
    {
        int levels = 0;
        for (; node != null; node = node.Next)
        {
            levels++;
        }
        return levels;
    }

    static MapperConfiguration NodeConfiguration(int maxDepth) => new(c => c.CreateMap<Node, NodeDto>().MaxDepth(maxDepth));

    [Fact]
    public void Two_alternating_type_pairs_keep_their_own_depth()
    {
        var mapper = new MapperConfiguration(c =>
        {
            c.CreateMap<A, ADto>().MaxDepth(2);
            c.CreateMap<B, BDto>().MaxDepth(5);
        }).CreateMapper();
        A source = null;
        for (int i = 0; i < 10; i++)
        {
            source = new A { Next = new B { Next = source } };
        }
        var result = mapper.Map<ADto>(source);
        int levels = 0;
        for (var a = result; a != null; a = a.Next?.Next)
        {
            levels += a.Next == null ? 1 : 2;
        }
        levels.ShouldBe(4);
    }

    [Fact]
    public void Three_alternating_type_pairs_keep_their_own_depth()
    {
        var mapper = new MapperConfiguration(c =>
        {
            c.CreateMap<X, XDto>().MaxDepth(2);
            c.CreateMap<Y, YDto>().MaxDepth(4);
            c.CreateMap<Z, ZDto>().MaxDepth(6);
        }).CreateMapper();
        X source = null;
        for (int i = 0; i < 10; i++)
        {
            source = new X { Next = new Y { Next = new Z { Next = source } } };
        }
        object level = mapper.Map<XDto>(source);
        var levels = new List<Type>();
        while (level != null)
        {
            levels.Add(level.GetType());
            level = level switch { XDto x => x.Next, YDto y => y.Next, _ => ((ZDto)level).Next };
        }
        levels.ShouldBe([typeof(XDto), typeof(YDto), typeof(ZDto), typeof(XDto), typeof(YDto), typeof(ZDto)]);
    }

    // The custom code maps several times with the one context that it receives
    static List<int> MapInOneContext(Func<IRuntimeMapper, List<int>> nested)
    {
        var mapper = new MapperConfiguration(c =>
        {
            c.CreateMap<Node, NodeDto>().MaxDepth(3);
            c.CreateMap<Outer, OuterDto>().ForMember(d => d.Levels, o => o.MapFrom((s, d, m, context) => nested(context.Mapper)));
        }).CreateMapper();
        return mapper.Map<OuterDto>(new Outer(), _ => { }).Levels;
    }

    [Fact]
    public void A_second_nested_call_in_the_same_context_starts_at_depth_1() =>
        MapInOneContext(mapper => [Levels(mapper.Map<NodeDto>(Chain(9))), Levels(mapper.Map<NodeDto>(Chain(9)))]).ShouldBe([3, 3]);

    [Fact]
    public void An_exception_of_a_nested_level_leaves_the_counters_right() =>
        MapInOneContext(mapper =>
        {
            Should.Throw<Exception>(() => mapper.Map<NodeDto>(Chain(3, failAtEnd: true)));
            return [Levels(mapper.Map<NodeDto>(Chain(9)))];
        }).ShouldBe([3]);

    [Fact]
    public void A_second_root_call_starts_at_depth_1()
    {
        var mapper = NodeConfiguration(3).CreateMapper();
        Levels(mapper.Map<NodeDto>(Chain(9))).ShouldBe(3);
        Levels(mapper.Map<NodeDto>(Chain(9))).ShouldBe(3);
    }

    [Fact]
    public void The_same_type_pair_in_two_configurations_keeps_two_limits()
    {
        IMapper two = NodeConfiguration(2).CreateMapper(), four = NodeConfiguration(4).CreateMapper();
        Levels(two.Map<NodeDto>(Chain(9))).ShouldBe(2);
        Levels(four.Map<NodeDto>(Chain(9))).ShouldBe(4);
        Levels(two.Map<NodeDto>(Chain(9))).ShouldBe(2);
    }

    static void CounterCallThrows<TException>(string method, bool onDefaultContext) where TException : Exception
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var configuration = NodeConfiguration(3);
        var mapper = configuration.CreateMapper();
        var context = onDefaultContext
            ? typeof(Mapper).GetField("_defaultContext", flags).GetValue(mapper)
            : typeof(ResolutionContext).GetConstructors(flags).Single().Invoke([mapper, null]);
        var counter = typeof(ResolutionContext).GetMethod(method, flags);
        var typeMap = configuration.Internal().FindTypeMapFor<Node, NodeDto>();
        Should.Throw<TargetInvocationException>(() => counter.Invoke(context, [typeMap])).InnerException.ShouldBeOfType<TException>();
    }

    [Theory]
    [InlineData("OverTypeDepth")]
    [InlineData("IncrementTypeDepth")]
    [InlineData("DecrementTypeDepth")]
    public void The_default_context_has_no_counters(string method) => CounterCallThrows<InvalidOperationException>(method, true);

    [Theory]
    [InlineData("IncrementTypeDepth")]
    [InlineData("DecrementTypeDepth")]
    public void A_change_of_a_counter_that_does_not_exist_fails(string method) => CounterCallThrows<KeyNotFoundException>(method, false);
}
