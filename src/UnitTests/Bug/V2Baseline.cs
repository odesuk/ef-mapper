using System.Dynamic;
using System.Linq.Expressions;
using EFMapper.Internal;
using EFMapper.Internal.Mappers;

namespace EFMapper.UnitTests.Bug;

// Top level because an extension method cannot live in a nested class.
public static class V2BaselineExtensions
{
    public static string OrDash(this string value) => value ?? "-";
}

// Pins what 1.0.1 does today, including odd results, so that the 2.0 performance work
// cannot change mapped output or lose a recursion guard without a failed test.
// The id at the start of a test name is the id in the performance plan and its correctness probe.
public class V2Baseline
{
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    static IMapper Create(Action<IMapperConfigurationExpression> configure) => new MapperConfiguration(configure).CreateMapper();

    static IMapper Empty() => Create(_ => { });

    static string Chain(Action map)
    {
        var types = new List<string>();
        for (var e = Should.Throw<Exception>(map); e != null; e = e.InnerException)
        {
            types.Add(e.GetType().Name);
        }
        return string.Join(" > ", types);
    }

    // A guard that is lost must fail the test: a small stack of its own, and a time limit for a hang.
    static void OnOwnThread(int stackSize, Action action)
    {
        Exception error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception e) { error = e; }
        }, stackSize) { IsBackground = true };
        thread.Start();
        thread.Join(Limit).ShouldBeTrue("timeout");
        if (error != null)
        {
            throw new Exception("failed on the test thread", error);
        }
    }

    static int Levels<T>(T node, Func<T, T> next) where T : class
    {
        int levels = 0;
        for (; node != null; node = next(node))
        {
            levels++;
        }
        return levels;
    }

    // 1. collections and MaxDepth

    public class Ints
    {
        public List<int> Ids { get; set; }
        public string Extra { get; set; }
    }

    public class IntsDto
    {
        public List<int> Ids { get; set; }
    }

    public class IntsDtoWithExtra : IntsDto
    {
        public string Extra { get; set; }
    }

    public class ArrayHolder
    {
        public int[] Ids { get; set; }
    }

    public class ArrayHolderDto
    {
        public int[] Ids { get; set; }
    }

    [Fact]
    public void B1_MaxDepth_1_empties_a_list_member() =>
        Create(c => c.CreateMap<Ints, IntsDto>().MaxDepth(1)).Map<IntsDto>(new Ints { Ids = [1, 2, 3] }).Ids.ShouldBe(new int[0]);

    [Fact]
    public void B1b_Without_MaxDepth_a_list_member_is_full() =>
        Create(c => c.CreateMap<Ints, IntsDto>()).Map<IntsDto>(new Ints { Ids = [1, 2, 3] }).Ids.ShouldBe(new[] { 1, 2, 3 });

    [Fact]
    public void B1i_MaxDepth_1_keeps_all_items_of_an_array_member() =>
        Create(c => c.CreateMap<ArrayHolder, ArrayHolderDto>().MaxDepth(1))
            .Map<ArrayHolderDto>(new ArrayHolder { Ids = [1, 2, 3] }).Ids.ShouldBe(new[] { 1, 2, 3 });

    // 2. list subclasses and list identity

    public class ReversedList : List<int>
    {
        public new IEnumerator<int> GetEnumerator()
        {
            for (int i = Count - 1; i >= 0; i--)
            {
                yield return this[i];
            }
        }
    }

    public class ClampingList : List<int>, ICollection<int>
    {
        void ICollection<int>.Add(int item) => base.Add(Math.Min(item, 100));
    }

    public class ClampingHolderDto
    {
        public List<int> Ids { get; } = new ClampingList();
    }

    public class Animal
    {
        public int Q { get; set; }
    }

    public class Dog : Animal
    {
    }

    [Fact]
    public void B2_A_source_list_is_read_through_its_own_GetEnumerator() =>
        Empty().Map<List<int>>(new ReversedList { 1, 2, 3 }).ShouldBe(new[] { 3, 2, 1 });

    [Fact]
    public void B3_A_list_mapped_into_itself_ends_empty()
    {
        var list = new List<int> { 1, 2, 3 };
        Empty().Map(list, list).ShouldBe(new int[0]);
    }

    [Fact]
    public void B3b_An_existing_destination_list_is_cleared_and_returned()
    {
        var existing = new List<int> { 9 };
        var result = Empty().Map(new List<int> { 1 }, existing);
        result.ShouldBeSameAs(existing);
        existing.ShouldBe(new[] { 1 });
    }

    [Fact]
    public void B4_A_destination_list_is_filled_through_its_own_Add() =>
        Empty().Map(new List<int> { 5, 500 }, (List<int>)new ClampingList()).ShouldBe(new[] { 5, 100 });

    [Fact]
    public void B4b_A_get_only_list_member_is_filled_through_its_own_Add() =>
        Create(c => c.CreateMap<Ints, ClampingHolderDto>()).Map<ClampingHolderDto>(new Ints { Ids = [5, 500] })
            .Ids.ShouldBe(new[] { 5, 100 });

    [Fact]
    public void B6_An_inner_list_is_a_new_instance()
    {
        var inner = new List<int> { 1 };
        ReferenceEquals(Empty().Map<List<List<int>>>(new List<List<int>> { inner })[0], inner).ShouldBeFalse();
    }

    [Fact]
    public void B7_An_element_with_a_map_for_its_base_type_is_mapped_to_the_base_type()
    {
        var dog = new Dog { Q = 1 };
        var result = Create(c => c.CreateMap<Animal, Animal>()).Map<List<Animal>>(new List<Dog> { dog });
        ReferenceEquals(result[0], dog).ShouldBeFalse();
        result[0].GetType().Name.ShouldBe("Animal");
    }

    [Fact]
    public void B7b_An_element_without_a_map_is_assigned()
    {
        var dog = new Dog { Q = 1 };
        ReferenceEquals(Empty().Map<List<Animal>>(new List<Dog> { dog })[0], dog).ShouldBeTrue();
    }

    // 3. MapFrom shapes with null

    public class Customer
    {
        public string First { get; set; }
        public string Last { get; set; }
        public int Age { get; set; }
        public string With(string suffix) => First + suffix;
    }

    public class Order
    {
        public string Name { get; set; }
        public Customer Customer { get; set; }
        public int? Amount { get; set; }
        public List<Customer> Tags { get; set; }
        public int Audits { get; set; }
        public string Boom => throw new NullReferenceException("getter");
    }

    public class Result<T>
    {
        public T V { get; set; }
    }

    static string Describe(Customer customer) => customer == null ? "none" : customer.First;

    static string Audit(Order order)
    {
        order.Audits++;
        return "a";
    }

    static string Fail(Order order) => throw new FormatException();

    static string FailWithArgumentNull(Order order) => throw new ArgumentNullException();

    static T MapFrom<TResolved, T>(Expression<Func<Order, TResolved>> from, Order source = null) =>
        Create(c => c.CreateMap<Order, Result<T>>().ForMember(d => d.V, o => o.MapFrom(from)))
            .Map<Result<T>>(source ?? new Order()).V;

    static T MapFrom<T>(Expression<Func<Order, T>> from, Order source = null) => MapFrom<T, T>(from, source);

    static Order WithEmptyTag() => new() { Tags = [new Customer()] };

    [Fact]
    public void A1_Coalesce_keeps_the_left_value() =>
        MapFrom(s => s.Name ?? s.Customer.First, new Order { Name = "n" }).ShouldBe("n");

    [Fact]
    public void A2_A_written_null_check_is_honoured() =>
        MapFrom(s => s.Customer == null ? "none" : s.Customer.First + "x").ShouldBe("none");

    [Fact]
    public void A3_GetValueOrDefault_on_a_null_value() => MapFrom(s => s.Amount.GetValueOrDefault() + 5).ShouldBe(5);

    [Fact]
    public void A3b_HasValue_on_a_null_value() => MapFrom(s => s.Amount.HasValue ? 1 : 7).ShouldBe(7);

    [Fact]
    public void A4_Value_of_a_null_value_throws() =>
        Chain(() => MapFrom(s => s.Amount.Value * 2)).ShouldBe("EFMapperMappingException > InvalidOperationException");

    [Fact]
    public void A5_A_static_method_receives_null() => MapFrom(s => Describe(s.Customer) + "!").ShouldBe("none!");

    [Fact]
    public void A6_A_Linq_call_on_a_null_list_gives_null() =>
        MapFrom(s => string.Join(",", s.Tags.Select(t => t.First))).ShouldBeNull();

    [Fact]
    public void A8_A_null_reference_inside_a_lambda_gives_the_default() =>
        MapFrom(s => s.Tags.Any(i => i.First.Length > 1) || false, WithEmptyTag()).ShouldBeFalse();

    [Fact]
    public void A8b_A_null_reference_inside_a_lambda_of_a_pure_chain_throws() =>
        Chain(() => MapFrom(s => s.Tags.Any(i => i.First.Length > 1), WithEmptyTag()))
            .ShouldBe("EFMapperMappingException > NullReferenceException");

    [Fact]
    public void A9_Arithmetic_on_a_null_receiver_gives_zero_for_a_nullable_destination() =>
        MapFrom<int, int?>(s => s.Customer.Age + 1).ShouldBe(0);

    [Fact]
    public void A9b_A_member_of_a_null_receiver_gives_null_for_a_nullable_destination() =>
        MapFrom<int, int?>(s => s.Customer.Age).ShouldBeNull();

    [Fact]
    public void A10_A_getter_that_throws_NullReferenceException_in_an_expression_gives_null() =>
        MapFrom(s => s.Boom + "x").ShouldBeNull();

    [Fact]
    public void A10b_A_getter_that_throws_NullReferenceException_in_a_member_gives_null() => MapFrom(s => s.Boom).ShouldBeNull();

    [Fact]
    public void A11_An_extension_method_that_accepts_null_receives_it() => MapFrom(s => s.Name.OrDash() + "x").ShouldBe("-x");

    [Fact]
    public void A13_A_concatenation_over_a_null_relation_gives_null() =>
        MapFrom(s => s.Customer.First + " " + s.Customer.Last).ShouldBeNull();

    [Fact]
    public void F1_An_argument_of_a_call_on_a_null_receiver_is_still_evaluated()
    {
        var order = new Order();
        MapFrom(s => s.Customer.With(Audit(s)) + "", order).ShouldBeNull();
        order.Audits.ShouldBe(1);
    }

    [Fact]
    public void F2_An_argument_that_throws_on_a_null_receiver_fails_the_map() =>
        Chain(() => MapFrom(s => s.Customer.With(Fail(s)) + "")).ShouldBe("EFMapperMappingException > FormatException");

    [Fact]
    public void F3_An_argument_that_throws_ArgumentNullException_on_a_null_receiver_gives_null() =>
        MapFrom(s => s.Customer.With(FailWithArgumentNull(s)) + "").ShouldBeNull();

    [Fact]
    public void F4_A_short_circuit_and_over_a_null_receiver_is_false() =>
        MapFrom(s => s.Name != null && s.Customer.First != null).ShouldBeFalse();

    [Fact]
    public void F5_A_null_string_concatenates_as_empty() =>
        MapFrom(s => s.Customer.First + "x", new Order { Customer = new() }).ShouldBe("x");

    // 4a. exact depth of each route that recurses. A level is one mapped Node, the root is level 1.

    public class Node
    {
        public Node Next { get; set; }
        public int Value { get; set; }
    }

    public class NodeDto
    {
        public NodeDto Next { get; set; }
        public int Value { get; set; }
    }

    static Node NodeChain(int length)
    {
        Node node = null;
        for (int i = 0; i < length; i++)
        {
            node = new Node { Next = node };
        }
        return node;
    }

    static NodeDto MapNext(Node source, ResolutionContext context) =>
        source.Next == null ? null : context.Mapper.Map<NodeDto>(source.Next);

    static int NodeLevels(Action<IMappingExpression<Node, NodeDto>> route)
    {
        var mapper = Create(c => route(c.CreateMap<Node, NodeDto>().MaxDepth(5)));
        return Levels(mapper.Map<NodeDto>(NodeChain(100)), n => n.Next);
    }

    public class NextResolver : IValueResolver<Node, NodeDto, NodeDto>
    {
        public NodeDto Resolve(Node source, NodeDto destination, NodeDto member, ResolutionContext context) => MapNext(source, context);
    }

    public class NextMemberResolver : IMemberValueResolver<Node, NodeDto, Node, NodeDto>
    {
        public NodeDto Resolve(Node source, NodeDto destination, Node sourceMember, NodeDto member, ResolutionContext context) =>
            sourceMember == null ? null : context.Mapper.Map<NodeDto>(sourceMember);
    }

    public class NextConverter : IValueConverter<Node, NodeDto>
    {
        public NodeDto Convert(Node sourceMember, ResolutionContext context) =>
            sourceMember == null ? null : context.Mapper.Map<NodeDto>(sourceMember);
    }

    public class NextAction : IMappingAction<Node, NodeDto>
    {
        public void Process(Node source, NodeDto destination, ResolutionContext context) => destination.Next = MapNext(source, context);
    }

    [Fact]
    public void R01_MapFrom_with_context_maps_5_levels() =>
        NodeLevels(m => m.ForMember(d => d.Next, o => o.MapFrom((s, _, _, context) => MapNext(s, context)))).ShouldBe(5);

    [Fact]
    public void R02_IValueResolver_maps_5_levels() =>
        NodeLevels(m => m.ForMember(d => d.Next, o => o.MapFrom(new NextResolver()))).ShouldBe(5);

    [Fact]
    public void R03_IMemberValueResolver_maps_5_levels() =>
        NodeLevels(m => m.ForMember(d => d.Next, o => o.MapFrom(new NextMemberResolver(), s => s.Next))).ShouldBe(5);

    [Fact]
    public void R04_IValueConverter_maps_5_levels() =>
        NodeLevels(m => m.ForMember(d => d.Next, o => o.ConvertUsing(new NextConverter(), s => s.Next))).ShouldBe(5);

    [Fact]
    public void R05_AfterMap_with_context_maps_5_levels() =>
        NodeLevels(m => m.ForMember(d => d.Next, o => o.Ignore())
            .AfterMap((s, d, context) => d.Next = MapNext(s, context))).ShouldBe(5);

    [Fact]
    public void R06_IMappingAction_maps_5_levels() =>
        NodeLevels(m => m.ForMember(d => d.Next, o => o.Ignore()).AfterMap<NextAction>()).ShouldBe(5);

    [Fact]
    public void R07_BeforeMap_with_context_maps_5_levels() =>
        NodeLevels(m => m.ForMember(d => d.Next, o => o.Ignore())
            .BeforeMap((s, d, context) => d.Next = MapNext(s, context))).ShouldBe(5);

    [Fact]
    public void R08_Condition_with_context_runs_5_times()
    {
        int calls = 0;
        NodeLevels(m => m.ForMember(d => d.Next, o => o.Ignore()).ForMember(d => d.Value, o => o.Condition((s, _, _, _, context) =>
        {
            calls++;
            MapNext(s, context);
            return true;
        })));
        calls.ShouldBe(5);
    }

    [Fact]
    public void R09_PreCondition_with_context_runs_5_times()
    {
        int calls = 0;
        NodeLevels(m => m.ForMember(d => d.Next, o => o.Ignore()).ForMember(d => d.Value, o => o.PreCondition((s, context) =>
        {
            calls++;
            MapNext(s, context);
            return true;
        })));
        calls.ShouldBe(5);
    }

    public class NextBox
    {
        public BoxedDto Next { get; set; }
    }

    public class BoxedDto
    {
        public NextBox Box { get; set; }
    }

    [Fact]
    public void R10_ForPath_maps_5_levels()
    {
        var mapper = Create(c => c.CreateMap<Node, BoxedDto>().MaxDepth(5).ForPath(d => d.Box.Next, o => o.MapFrom(s => s.Next)));
        Levels(mapper.Map<BoxedDto>(NodeChain(100)), n => n.Box?.Next).ShouldBe(5);
    }

    public class CtorDto
    {
        public CtorDto(CtorDto next) => Next = next;
        public CtorDto Next { get; }
    }

    [Fact]
    public void R11_ForCtorParam_with_context_maps_5_levels()
    {
        var mapper = Create(c => c.CreateMap<Node, CtorDto>().MaxDepth(5).ForCtorParam("next",
            o => o.MapFrom((s, context) => s.Next == null ? null : context.Mapper.Map<CtorDto>(s.Next))));
        Levels(mapper.Map<CtorDto>(NodeChain(100)), n => n.Next).ShouldBe(5);
    }

    public class Link
    {
        public LinkedNode Target { get; set; }
    }

    public class LinkDto
    {
        public LinkedNodeDto Target { get; set; }
    }

    public class LinkedNode
    {
        public Link Next { get; set; }
    }

    public class LinkedNodeDto
    {
        public LinkDto Next { get; set; }
    }

    static LinkDto MapLink(Link source, ResolutionContext context) =>
        new() { Target = source?.Target == null ? null : context.Mapper.Map<LinkedNodeDto>(source.Target) };

    // Counts LinkedNode -> LinkedNodeDto levels; the Link pair in between has no limit of its own.
    static int LinkedLevels(Action<IMapperConfigurationExpression> route)
    {
        var mapper = Create(c =>
        {
            c.CreateMap<LinkedNode, LinkedNodeDto>().MaxDepth(5);
            route(c);
        });
        LinkedNode node = null;
        for (int i = 0; i < 100; i++)
        {
            node = new LinkedNode { Next = new Link { Target = node } };
        }
        return Levels(mapper.Map<LinkedNodeDto>(node), n => n.Next?.Target);
    }

    public class LinkMapper : ObjectMapper<Link, LinkDto>
    {
        public override LinkDto Map(Link source, LinkDto destination, Type sourceType, Type destinationType, ResolutionContext context) =>
            MapLink(source, context);
    }

    [Fact]
    public void R12_A_member_map_with_ConvertUsing_and_context_maps_5_levels() =>
        LinkedLevels(c => c.CreateMap<Link, LinkDto>().ConvertUsing((s, _, context) => MapLink(s, context))).ShouldBe(5);

    [Fact]
    public void R13_A_custom_ObjectMapper_maps_5_levels() =>
        LinkedLevels(c => c.Internal().Mappers.Insert(0, new LinkMapper())).ShouldBe(5);

    public class ObjectNode
    {
        public object Next { get; set; }
    }

    public class ObjectNodeDto
    {
        public ObjectNodeDto Next { get; set; }
    }

    [Fact]
    public void R14_An_object_member_maps_5_levels()
    {
        var mapper = Create(c => c.CreateMap<ObjectNode, ObjectNodeDto>().MaxDepth(5));
        ObjectNode node = null;
        for (int i = 0; i < 100; i++)
        {
            node = new ObjectNode { Next = node };
        }
        // The typed root call keeps clear of defect D2, which involves a root call through Map<TDestination>(object).
        Levels(mapper.Map<ObjectNode, ObjectNodeDto>(node), n => n.Next).ShouldBe(5);
    }

    public interface INode
    {
    }

    public class InterfaceNode : INode
    {
        public INode Next { get; set; }
    }

    public class InterfaceNodeDto
    {
        public InterfaceNodeDto Next { get; set; }
    }

    [Fact]
    public void R15_An_interface_member_maps_5_levels()
    {
        var mapper = Create(c => c.CreateMap<InterfaceNode, InterfaceNodeDto>().MaxDepth(5));
        InterfaceNode node = null;
        for (int i = 0; i < 100; i++)
        {
            node = new InterfaceNode { Next = node };
        }
        Levels(mapper.Map<InterfaceNode, InterfaceNodeDto>(node), n => n.Next).ShouldBe(5);
    }

    public class GridNode
    {
        public GridNode[,] Next { get; set; }
    }

    public class GridNodeDto
    {
        public GridNodeDto[,] Next { get; set; }
    }

    [Fact]
    public void R16_A_multidimensional_array_member_maps_5_levels()
    {
        var mapper = Create(c => c.CreateMap<GridNode, GridNodeDto>().MaxDepth(5));
        var node = new GridNode();
        for (int i = 1; i < 100; i++)
        {
            node = new GridNode { Next = new[,] { { node } } };
        }
        Levels(mapper.Map<GridNodeDto>(node), n => n.Next is { Length: > 0 } next ? next[0, 0] : null).ShouldBe(5);
    }

    public class Generic<T>
    {
        public Generic<T> Next { get; set; }
    }

    public class GenericDto<T>
    {
        public GenericDto<T> Next { get; set; }
    }

    [Fact]
    public void R17_An_open_generic_closed_at_run_time_maps_5_levels() => OnOwnThread(1024 * 1024, () =>
    {
        var mapper = Create(c => c.CreateMap(typeof(Generic<>), typeof(GenericDto<>)).MaxDepth(5));
        Generic<int> node = null;
        for (int i = 0; i < 100; i++)
        {
            node = new Generic<int> { Next = node };
        }
        Levels(mapper.Map<GenericDto<int>>(node), n => n.Next).ShouldBe(5);
    });

    public class Leaf : Node
    {
    }

    public class LeafDto : NodeDto
    {
    }

    [Fact]
    public void R18_A_derived_map_maps_5_levels()
    {
        var mapper = Create(c =>
        {
            c.CreateMap<Node, NodeDto>().MaxDepth(5).Include<Leaf, LeafDto>();
            c.CreateMap<Leaf, LeafDto>();
        });
        Node node = null;
        for (int i = 0; i < 100; i++)
        {
            node = new Leaf { Next = node };
        }
        var result = mapper.Map<NodeDto>(node);
        result.ShouldBeOfType<LeafDto>();
        Levels(result, n => n.Next).ShouldBe(5);
    }

    // 4b. a captured IMapper starts a new context on each level, so only the stack check stops it

    static void StackCheckStops(Func<IMapper, Node, NodeDto> nested)
    {
        OnOwnThread(1024 * 1024, () =>
        {
            IMapper mapper = null;
            mapper = Create(c => c.CreateMap<Node, NodeDto>().ConvertUsing((s, _) =>
                new NodeDto { Next = s.Next == null ? null : nested(mapper, s.Next) }));
            ShouldOverflowTwice(mapper);
        });
    }

    static void ShouldOverflowTwice(IMapper mapper)
    {
        var root = NodeChain(100_000);
        for (int run = 0; run < 2; run++)
        {
            var exception = Should.Throw<Exception>(() => mapper.Map<NodeDto>(root));
            while (exception.InnerException != null)
            {
                exception = exception.InnerException;
            }
            exception.GetType().ShouldBe(typeof(InsufficientExecutionStackException));
        }
    }

    [Fact]
    public void S1_Stack_check_stops_Map_of_object() => StackCheckStops((m, s) => m.Map<NodeDto>(s));

    [Fact]
    public void S2_Stack_check_stops_Map_of_source_type() => StackCheckStops((m, s) => m.Map<Node, NodeDto>(s));

    [Fact]
    public void S3_Stack_check_stops_Map_into_a_destination() => StackCheckStops((m, s) => m.Map(s, new NodeDto()));

    [Fact]
    public void S4_Stack_check_stops_Map_with_runtime_types() =>
        StackCheckStops((m, s) => (NodeDto)m.Map(s, typeof(Node), typeof(NodeDto)));

    [Fact]
    public void S5_Stack_check_stops_Map_with_options() => StackCheckStops((m, s) => m.Map<NodeDto>(s, _ => { }));

    [Fact]
    public void S6_Stack_check_stops_PreserveReferences_without_MaxDepth() => OnOwnThread(1024 * 1024, () =>
        ShouldOverflowTwice(Create(c => c.CreateMap<Node, NodeDto>().PreserveReferences())));

    // 4c. explicit PreserveReferences has no depth limit; a recursive map without it has 64

    [Fact]
    public void C1_PreserveReferences_maps_all_200_levels()
    {
        var mapper = Create(c => c.CreateMap<Node, NodeDto>().PreserveReferences());
        Levels(mapper.Map<NodeDto>(NodeChain(200)), n => n.Next).ShouldBe(200);
    }

    [Fact]
    public void C2_A_default_recursive_map_maps_64_levels()
    {
        var mapper = Create(c => c.CreateMap<Node, NodeDto>());
        Levels(mapper.Map<NodeDto>(NodeChain(200)), n => n.Next).ShouldBe(64);
    }

    // 4d. shared references: without the reference cache this takes 2^60 maps

    public class Fork
    {
        public Fork Left { get; set; }
        public Fork Right { get; set; }
    }

    public class ForkDto
    {
        public ForkDto Left { get; set; }
        public ForkDto Right { get; set; }
    }

    [Fact]
    public void D_A_shared_reference_is_mapped_once() => OnOwnThread(1024 * 1024, () =>
    {
        int mapped = 0;
        var mapper = Create(c => c.CreateMap<Fork, ForkDto>().BeforeMap((_, _) => mapped++));
        Fork source = null;
        for (int i = 0; i < 60; i++)
        {
            source = new Fork { Left = source, Right = source };
        }
        int levels = 0;
        for (var node = mapper.Map<ForkDto>(source); node != null; node = node.Left)
        {
            levels++;
            node.Left.ShouldBeSameAs(node.Right);
        }
        levels.ShouldBe(60);
        mapped.ShouldBe(60);
    });

    // 4e. the limit belongs to the configuration, not to the type pair in the process

    [Fact]
    public void E_Two_configurations_keep_their_own_limit()
    {
        var two = Create(c => c.CreateMap<Node, NodeDto>().MaxDepth(2));
        var five = Create(c => c.CreateMap<Node, NodeDto>().MaxDepth(5));
        var source = NodeChain(100);
        for (int i = 0; i < 2; i++)
        {
            Levels(two.Map<NodeDto>(source), n => n.Next).ShouldBe(2);
            Levels(five.Map<NodeDto>(source), n => n.Next).ShouldBe(5);
        }
    }

    // 5. caches that must stay per profile, per configuration and per source type

    public class Account
    {
        public int Id { get; set; }
        public string Secret { get; set; }
    }

    public class DictionaryOpen
    {
        public Dictionary<string, object> V { get; set; }
    }

    public class DictionaryFiltered
    {
        public Dictionary<string, object> V { get; set; }
    }

    public class ExpandoOpen
    {
        public ExpandoObject V { get; set; }
    }

    public class ExpandoFiltered
    {
        public ExpandoObject V { get; set; }
    }

    public class OpenDto
    {
        public Account V { get; set; }
    }

    public class FilteredDto
    {
        public Account V { get; set; }
    }

    static Dictionary<string, object> AccountValues() => new() { ["Id"] = 1, ["Secret"] = "s" };

    static ExpandoObject AccountExpando()
    {
        var expando = new ExpandoObject();
        foreach (var (key, value) in AccountValues())
        {
            ((IDictionary<string, object>)expando)[key] = value;
        }
        return expando;
    }

    // CreateProfile rather than Profile classes, so assembly scanning tests do not pick them up.
    static void EachProfileKeepsItsFilter<TOpen, TFiltered>(TOpen open, TFiltered filtered,
        Func<OpenDto, Account> openMember, Func<FilteredDto, Account> filteredMember)
    {
        foreach (bool openFirst in new[] { true, false })
        {
            var mapper = Create(c =>
            {
                c.CreateProfile("Open", p => p.CreateMap<TOpen, OpenDto>());
                c.CreateProfile("Filtered", p =>
                {
                    p.ShouldMapProperty = property => property.Name != "Secret";
                    p.CreateMap<TFiltered, FilteredDto>();
                });
            });
            Account a = null, b = null;
            if (openFirst)
            {
                a = openMember(mapper.Map<OpenDto>(open));
            }
            b = filteredMember(mapper.Map<FilteredDto>(filtered));
            a ??= openMember(mapper.Map<OpenDto>(open));
            (a.Id, a.Secret).ShouldBe((1, "s"));
            (b.Id, b.Secret).ShouldBe((1, null));
        }
    }

    [Fact]
    public void P1_The_profile_filter_applies_to_a_dictionary_member() => EachProfileKeepsItsFilter(
        new DictionaryOpen { V = AccountValues() }, new DictionaryFiltered { V = AccountValues() }, d => d.V, d => d.V);

    [Fact]
    public void P2_The_profile_filter_applies_to_an_ExpandoObject_member() => EachProfileKeepsItsFilter(
        new ExpandoOpen { V = AccountExpando() }, new ExpandoFiltered { V = AccountExpando() }, d => d.V, d => d.V);

    [Fact]
    public void C1cfg_Two_configurations_keep_their_own_property_filter()
    {
        var all = Empty().Map<Account>(AccountValues());
        var filtered = Create(c => c.ShouldMapProperty = p => p.Name != "Secret").Map<Account>(AccountValues());
        (all.Id, all.Secret).ShouldBe((1, "s"));
        (filtered.Id, filtered.Secret).ShouldBe((1, null));
    }

    public class Tagged
    {
        public string Tag { get; set; }
    }

    public class TaggingConverter(string tag) : ITypeConverter<Ints, Tagged>
    {
        public Tagged Convert(Ints source, Tagged destination, ResolutionContext context) => new() { Tag = tag };
    }

    [Fact]
    public void D4_Each_mapper_uses_its_own_service_constructor()
    {
        var configuration = new MapperConfiguration(c => c.CreateMap<Ints, Tagged>().ConvertUsing<TaggingConverter>());
        var a = configuration.CreateMapper(_ => new TaggingConverter("A"));
        var b = configuration.CreateMapper(_ => new TaggingConverter("B"));
        a.Map<Tagged>(new Ints()).Tag.ShouldBe("A");
        b.Map<Tagged>(new Ints()).Tag.ShouldBe("B");
    }

    [Fact]
    public void D3_Map_of_object_picks_the_plan_of_each_source_type()
    {
        var mapper = Create(c =>
        {
            c.CreateMap<Ints, IntsDto>();
            c.CreateMap<Ints, IntsDtoWithExtra>();
        });
        mapper.Map<IntsDto>(new Ints { Ids = [7] }).Ids.ShouldBe(new[] { 7 });
        mapper.Map<IntsDto>(new Dictionary<string, object> { ["Ids"] = new List<int> { 8 } }).Ids.ShouldBe(new[] { 8 });
    }

    [Fact]
    public void E1_CompileMappings_fails_on_a_projection_map()
    {
        var configuration = new MapperConfiguration(c => c.CreateProjection<Ints, IntsDto>());
        Chain(configuration.CompileMappings).ShouldBe("EFMapperConfigurationException > InvalidOperationException");
    }

    [Fact]
    public void J1_CompileMappings_with_two_failing_maps_reports_one_failure()
    {
        var configuration = new MapperConfiguration(c =>
        {
            c.CreateProjection<Ints, IntsDto>();
            c.CreateProjection<Order, Account>();
        });
        Chain(configuration.CompileMappings).ShouldBe("EFMapperConfigurationException > InvalidOperationException");
    }
}
