using System.Linq.Expressions;
using System.Reflection;
using EFMapper.Configuration;
using EFMapper.Features;
using EFMapper.Internal;
using EFMapper.Internal.Mappers;

namespace EFMapper.UnitTests.Bug;

// The depth limit (CVE-2026-32933, CVE-2026-128081, CVE-2026-128082) stops recursion through deep and shared input.
// A map that cannot recurse may run without its counter; these tests pin what must not change with that.
public class DepthElisionTests
{
    static MapperConfiguration Configure(Action<IMapperConfigurationExpression> configure) => new(configure);

    static IMapper Create(Action<IMapperConfigurationExpression> configure) => Configure(configure).CreateMapper();

    static int Levels<T>(T node, Func<T, T> next) where T : class
    {
        int levels = 0;
        for (; node != null; node = next(node))
        {
            levels++;
        }
        return levels;
    }

    // a, b. collections below MaxDepth(1)

    public class Collections
    {
        public List<int> List { get; set; }
        public int[] Array { get; set; }
        public Dictionary<string, int> Dictionary { get; set; }
        public HashSet<int> Set { get; set; }
        public List<int> Numbers { get; set; }
        public List<int> CtorList { get; set; }
    }

    public class CollectionsDto
    {
        public CollectionsDto(List<int> ctorList) => CtorList = ctorList;
        public List<int> CtorList { get; }
        public List<int> List { get; set; }
        public int[] Array { get; set; }
        public Dictionary<string, int> Dictionary { get; set; }
        public HashSet<int> Set { get; set; }
        public List<int> Resolved { get; set; }
    }

    static Collections FilledCollections() => new()
    {
        List = [1, 2],
        Array = [1, 2],
        Dictionary = new() { ["a"] = 1 },
        Set = [1, 2],
        Numbers = [1, 2],
        CtorList = [1, 2]
    };

    static IMapper CollectionsMapper() => Create(cfg => cfg.CreateMap<Collections, CollectionsDto>().MaxDepth(1)
        .ForMember(d => d.Resolved, o => o.MapFrom(s => s.Numbers.Select(n => n * 2).ToList())));

    [Fact]
    public void MaxDepth_1_keeps_non_array_collections_empty()
    {
        var result = CollectionsMapper().Map<CollectionsDto>(FilledCollections());
        result.List.ShouldBeEmpty();
        result.Array.ShouldBe([1, 2]);
        result.Dictionary.ShouldBeEmpty();
        result.Set.ShouldBeEmpty();
        result.Resolved.ShouldBeEmpty();
        result.CtorList.ShouldBeEmpty();
    }

    [Fact]
    public void MaxDepth_1_clears_the_filled_collections_of_an_existing_destination()
    {
        List<int> list = [7], resolved = [7], ctorList = [7];
        var dictionary = new Dictionary<string, int> { ["z"] = 7 };
        HashSet<int> set = [7];
        var destination = new CollectionsDto(ctorList) { List = list, Array = [7], Dictionary = dictionary, Set = set, Resolved = resolved };
        var result = CollectionsMapper().Map(FilledCollections(), destination);
        result.ShouldBeSameAs(destination);
        result.List.ShouldBeSameAs(list);
        list.ShouldBeEmpty();
        result.Dictionary.ShouldBeSameAs(dictionary);
        dictionary.ShouldBeEmpty();
        result.Set.ShouldBeSameAs(set);
        set.ShouldBeEmpty();
        result.Resolved.ShouldBeSameAs(resolved);
        resolved.ShouldBeEmpty();
        result.Array.ShouldBe([1, 2]);
        result.CtorList.ShouldBeSameAs(ctorList);
        ctorList.ShouldBeEmpty();
    }

    public class PathSource
    {
        public List<int> Items { get; set; }
    }

    public class DerivedPathSource : PathSource
    {
    }

    public class PathHolder
    {
        public List<int> Items { get; set; }
    }

    public class PathTarget
    {
        public PathHolder Holder { get; set; }
    }

    public class DerivedPathTarget : PathTarget
    {
    }

    public class Node
    {
        public Node Next { get; set; }
    }

    public class NodeDto
    {
        public NodeDto Next { get; set; }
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

    // a, g. a ForPath that a derived map inherits counts against the base map, beside a recursive map
    [Fact]
    public void An_inherited_ForPath_list_beside_a_recursive_map()
    {
        var mapper = Create(cfg =>
        {
            cfg.CreateMap<PathSource, PathTarget>().MaxDepth(1).ForPath(d => d.Holder.Items, o => o.MapFrom(s => s.Items));
            cfg.CreateMap<DerivedPathSource, DerivedPathTarget>().IncludeBase<PathSource, PathTarget>();
            cfg.CreateMap<Node, NodeDto>().MaxDepth(5);
        });
        mapper.Map<DerivedPathTarget>(new DerivedPathSource { Items = [1, 2] }).Holder.Items.ShouldBe([1, 2]);
        mapper.Map<PathTarget>(new PathSource { Items = [1, 2] }).Holder.Items.ShouldBeEmpty();
        Levels(mapper.Map<NodeDto>(NodeChain(100)), n => n.Next).ShouldBe(5);
    }

    // c. a skipped list is not enumerated

    public class Lazy
    {
        int _enumerations;

        public IEnumerable<int> Items
        {
            get
            {
                return Read();
                IEnumerable<int> Read()
                {
                    _enumerations++;
                    yield return 1;
                }
            }
        }

        public int Enumerations() => _enumerations;
    }

    public class LazyDto
    {
        public List<int> Items { get; set; }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    public void A_lazy_source_is_enumerated_only_above_MaxDepth_1(int maxDepth, int enumerations)
    {
        var mapper = Create(cfg => cfg.CreateMap<Lazy, LazyDto>().MaxDepth(maxDepth));
        var source = new Lazy();
        mapper.Map<LazyDto>(source).Items.Count.ShouldBe(enumerations);
        source.Enumerations().ShouldBe(enumerations);
    }

    // d. recursion that the cycle check does not see

    public class DictionaryNode
    {
        public Dictionary<string, DictionaryNode> Children { get; set; }
    }

    public class DictionaryNodeDto
    {
        public Dictionary<string, DictionaryNodeDto> Children { get; set; }
    }

    public class GroupNode
    {
        public List<List<GroupNode>> Groups { get; set; }
    }

    public class GroupNodeDto
    {
        public List<List<GroupNodeDto>> Groups { get; set; }
    }

    [Fact]
    public void Recursion_through_a_dictionary_member_stops_at_the_exact_depth()
    {
        var mapper = Create(cfg => cfg.CreateMap<DictionaryNode, DictionaryNodeDto>().MaxDepth(5));
        var source = new DictionaryNode { Children = [] };
        for (int i = 1; i < 100; i++)
        {
            source = new DictionaryNode { Children = new() { ["a"] = source } };
        }
        Levels(mapper.Map<DictionaryNodeDto>(source), n => n.Children.Values.SingleOrDefault()).ShouldBe(5);
    }

    [Fact]
    public void Recursion_through_a_nested_list_member_stops_at_the_exact_depth()
    {
        var mapper = Create(cfg => cfg.CreateMap<GroupNode, GroupNodeDto>().MaxDepth(5));
        var source = new GroupNode { Groups = [] };
        for (int i = 1; i < 100; i++)
        {
            source = new GroupNode { Groups = [[source]] };
        }
        Levels(mapper.Map<GroupNodeDto>(source), n => n.Groups.SingleOrDefault()?.SingleOrDefault()).ShouldBe(5);
    }

    // e. a nested map without MaxDepth uses the context of the map above it

    public class Outer
    {
        public Inner Child { get; set; }
    }

    public class OuterDto
    {
        public InnerDto Child { get; set; }
    }

    public class Inner
    {
        public int Value { get; set; }
    }

    public class InnerDto
    {
        public int Value { get; set; }
        public bool HasCache { get; set; }
    }

    [Fact]
    public void A_nested_AfterMap_gets_a_usable_context_below_a_map_with_MaxDepth()
    {
        var mapper = Create(cfg =>
        {
            cfg.CreateMap<Outer, OuterDto>().MaxDepth(5);
            // InstanceCache throws on the shared context of a call without options
            cfg.CreateMap<Inner, InnerDto>().ForMember(d => d.HasCache, o => o.Ignore())
                .AfterMap((source, destination, context) => destination.HasCache = context.InstanceCache != null);
        });
        mapper.Map<OuterDto>(new Outer { Child = new Inner { Value = 3 } }).Child.HasCache.ShouldBeTrue();
    }

    // f. a list in a member typed as object, then a root call for the same list types

    public class Box
    {
        public object Value { get; set; }
    }

    public class BoxDto
    {
        public List<int> Value { get; set; }
    }

    // A record of the present result, not of wanted behaviour. The root call must never return an empty list.
    [Fact]
    public void Records_the_root_list_call_after_a_list_in_an_object_member()
    {
        var mapper = Create(cfg => cfg.CreateMap<Box, BoxDto>().MaxDepth(1));
        mapper.Map<BoxDto>(new Box { Value = new List<int> { 1, 2 } }).Value.ShouldBeEmpty();
        Should.Throw<EFMapperMappingException>(() => mapper.Map<List<int>>((object)new List<int> { 1, 2 }))
            .InnerException.ShouldBeOfType<InvalidOperationException>();
    }

    // h. user code keeps context.Mapper and starts a recursion that only the counter of the inner map stops

    public class Keeper
    {
        public IRuntimeMapper Mapper { get; set; }
    }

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

    public class ForkHolder
    {
        public int Mark { get; set; }
        public Fork Root { get; set; }
    }

    public class ForkHolderDto
    {
        public int Mark { get; set; }
        public ForkDto Root { get; set; }
    }

    public class KeepingResolver(Keeper keeper) : IValueResolver<ForkHolder, ForkHolderDto, int>
    {
        public int Resolve(ForkHolder source, ForkHolderDto destination, int destMember, ResolutionContext context)
        {
            keeper.Mapper = context.Mapper;
            return source.Mark;
        }
    }

    static IMapper KeeperMapper(string takenBy)
    {
        var keeper = new Keeper();
        return Create(cfg =>
        {
            var outer = cfg.CreateMap<ForkHolder, ForkHolderDto>().MaxDepth(1);
            switch (takenBy)
            {
                case "BeforeMap":
                    outer.BeforeMap((source, destination, context) => keeper.Mapper = context.Mapper);
                    break;
                case "class resolver":
                    outer.ForMember(d => d.Mark, o => o.MapFrom(new KeepingResolver(keeper)));
                    break;
                case "precondition":
                    outer.ForMember(d => d.Mark, o => o.PreCondition((source, context) =>
                    {
                        keeper.Mapper = context.Mapper;
                        return true;
                    }));
                    break;
            }
            cfg.CreateMap<Fork, ForkDto>().MaxDepth(5)
                .ForMember(d => d.Left, o => o.MapFrom((source, destination) => source.Left == null ? null : keeper.Mapper.Map<ForkDto>(source.Left)))
                .ForMember(d => d.Right, o => o.MapFrom((source, destination) => source.Right == null ? null : keeper.Mapper.Map<ForkDto>(source.Right)));
        });
    }

    static int Count(ForkDto node) => node == null ? 0 : 1 + Count(node.Left) + Count(node.Right);

    [Theory]
    [InlineData("BeforeMap")]
    [InlineData("class resolver")]
    [InlineData("precondition")]
    public void A_stored_context_mapper_keeps_the_exact_limit_of_an_inner_map(string takenBy)
    {
        var mapper = KeeperMapper(takenBy);

        var chain = new Fork();
        for (int i = 1; i < 100; i++)
        {
            chain = new Fork { Left = chain };
        }
        Levels(mapper.Map<ForkHolderDto>(new ForkHolder { Root = chain }).Root, n => n.Left).ShouldBe(5);

        // each node refers twice to the next one, so without the limit the 15 levels make 32767 objects
        var shared = new Fork();
        for (int i = 1; i < 15; i++)
        {
            shared = new Fork { Left = shared, Right = shared };
        }
        Count(mapper.Map<ForkHolderDto>(new ForkHolder { Root = shared }).Root).ShouldBe(31);
    }

    // i. a root list has one context for all its elements

    public class Shared
    {
        public int Value { get; set; }
    }

    public class SharedDto
    {
        public int Value { get; set; }
    }

    public class Item
    {
        public Shared Child { get; set; }
    }

    public class ItemDto
    {
        public SharedDto Child { get; set; }
    }

    [Fact]
    public void Elements_of_a_root_list_share_a_preserved_child()
    {
        var mapper = Create(cfg =>
        {
            cfg.CreateMap<Item, ItemDto>().MaxDepth(2);
            cfg.CreateMap<Shared, SharedDto>().PreserveReferences();
        });
        var child = new Shared();
        var result = mapper.Map<List<ItemDto>>(new List<Item> { new() { Child = child }, new() { Child = child } });
        result[1].Child.ShouldBeSameAs(result[0].Child);
    }

    // shape: which plans run without the counter

    public class Flat
    {
        public int Value { get; set; }
    }

    public class FlatDto
    {
        public int Value { get; set; }
    }

    public class FlatList
    {
        public List<Flat> Items { get; set; }
    }

    public class FlatListDto
    {
        public List<FlatDto> Items { get; set; }
    }

    public class FlatParent
    {
        public Flat Child { get; set; }
    }

    public class FlatParentDto
    {
        public FlatDto Child { get; set; }
    }

    public class ObjectParent
    {
        public object Child { get; set; }
    }

    public class ObjectParentDto
    {
        public FlatDto Child { get; set; }
    }

    public class InlinedParent
    {
        public ObjectParent Child { get; set; }
    }

    public class InlinedParentDto
    {
        public ObjectParentDto Child { get; set; }
    }

    public class Envelope<T>
    {
        public T Value { get; set; }
    }

    public class EnvelopeDto<T>
    {
        public T Value { get; set; }
    }

    public class Letter
    {
        public Envelope<int> Inner { get; set; }
    }

    // calls to the context and counter try blocks, in the plan and in the plans it invokes
    class ContextCalls : ExpressionVisitor
    {
        public readonly List<string> Found = [];

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(ResolutionContext))
            {
                Found.Add(node.Method.Name);
            }
            return base.VisitMethodCall(node);
        }

        protected override Expression VisitTry(TryExpression node)
        {
            if (node.Finally is MethodCallExpression { Method.Name: "DecrementTypeDepth" })
            {
                Found.Add("counter try");
            }
            return base.VisitTry(node);
        }
    }

    static List<string> Calls(MapperConfiguration configuration, Type source, Type destination)
    {
        var calls = new ContextCalls();
        calls.Visit(configuration.BuildExecutionPlan(source, destination));
        return calls.Found;
    }

    static void ShouldHaveNoCounter<TSource, TDestination>(MapperConfiguration configuration) =>
        Calls(configuration, typeof(TSource), typeof(TDestination)).ShouldBeEmpty();

    static void ShouldHaveCounter<TSource, TDestination>(MapperConfiguration configuration)
    {
        var calls = Calls(configuration, typeof(TSource), typeof(TDestination));
        calls.ShouldContain("IncrementTypeDepth");
        calls.ShouldContain("counter try");
    }

    [Fact]
    public void A_flat_MaxDepth_1_map_has_no_counter() =>
        ShouldHaveNoCounter<Flat, FlatDto>(Configure(cfg => cfg.CreateMap<Flat, FlatDto>().MaxDepth(1)));

    [Fact]
    public void A_MaxDepth_32_map_with_a_list_of_flat_items_has_no_counter()
    {
        var configuration = Configure(cfg =>
        {
            cfg.CreateMap<FlatList, FlatListDto>().MaxDepth(32);
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        });
        ShouldHaveNoCounter<FlatList, FlatListDto>(configuration);
        configuration.CreateMapper().Map<FlatListDto>(new FlatList { Items = [new() { Value = 3 }] })
            .Items.ShouldHaveSingleItem().Value.ShouldBe(3);
    }

    [Fact]
    public void A_map_with_a_nested_flat_map_that_has_MaxDepth_has_no_counter()
    {
        var configuration = Configure(cfg =>
        {
            cfg.CreateMap<FlatParent, FlatParentDto>().MaxDepth(1);
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        });
        ShouldHaveNoCounter<FlatParent, FlatParentDto>(configuration);
        configuration.CreateMapper().Map<FlatParentDto>(new FlatParent { Child = new() { Value = 3 } }).Child.Value.ShouldBe(3);
    }

    [Fact]
    public void A_recursive_map_keeps_its_counter() =>
        ShouldHaveCounter<Node, NodeDto>(Configure(cfg => cfg.CreateMap<Node, NodeDto>().MaxDepth(5)));

    [Fact]
    public void A_map_with_an_object_member_keeps_its_counter() =>
        ShouldHaveCounter<ObjectParent, ObjectParentDto>(Configure(cfg =>
        {
            cfg.CreateMap<ObjectParent, ObjectParentDto>().MaxDepth(1);
            cfg.CreateMap<Flat, FlatDto>();
        }));

    [Fact]
    public void Use_inside_an_inlined_nested_map()
    {
        var configuration = Configure(cfg =>
        {
            cfg.CreateMap<InlinedParent, InlinedParentDto>().MaxDepth(1);
            cfg.CreateMap<ObjectParent, ObjectParentDto>();
            cfg.CreateMap<Flat, FlatDto>();
        });
        ShouldHaveCounter<InlinedParent, InlinedParentDto>(configuration);
    }

    [Fact]
    public void A_map_that_preserves_references_keeps_its_counter() =>
        ShouldHaveCounter<Flat, FlatDto>(Configure(cfg => cfg.CreateMap<Flat, FlatDto>().MaxDepth(1).PreserveReferences()));

    [Fact]
    public void An_inherited_member_of_a_base_map_keeps_the_counter() =>
        ShouldHaveCounter<DerivedPathSource, DerivedPathTarget>(Configure(cfg =>
        {
            cfg.CreateMap<PathSource, PathTarget>().MaxDepth(1).ForPath(d => d.Holder.Items, o => o.MapFrom(s => s.Items));
            cfg.CreateMap<DerivedPathSource, DerivedPathTarget>().IncludeBase<PathSource, PathTarget>();
        }));

    [Fact]
    public void An_open_generic_map_keeps_all_counters() =>
        ShouldHaveCounter<Flat, FlatDto>(Configure(cfg =>
        {
            cfg.CreateMap(typeof(Envelope<>), typeof(EnvelopeDto<>));
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        }));

    // the redirect has no type map of its own and every configured map has a plan
    [Fact]
    public void An_open_generic_redirect_keeps_all_counters() =>
        ShouldHaveCounter<Flat, FlatDto>(Configure(cfg =>
        {
            cfg.CreateMap<Letter, PlainDto>();
            cfg.CreateMap(typeof(Letter), typeof(EnvelopeDto<>)).As(typeof(PlainDto));
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        }));

    [Fact]
    public void Closed_generic_sealed_during_Configure() =>
        ShouldHaveCounter<Envelope<int>, EnvelopeDto<int>>(Configure(cfg =>
        {
            cfg.CreateMap(typeof(Envelope<>), typeof(EnvelopeDto<>)).MaxDepth(1);
            cfg.CreateMap<Letter, EnvelopeDto<int>>().IncludeMembers(s => s.Inner);
        }));

    class UnusedMapper : IObjectMapper
    {
        public bool IsMatch(TypePair context) => false;
        public Expression MapExpression(IGlobalConfiguration configuration, ProfileMap profileMap, MemberMap memberMap,
            Expression sourceExpression, Expression destExpression) => throw new NotSupportedException();
    }

    [Fact]
    public void A_custom_object_mapper_keeps_all_counters() =>
        ShouldHaveCounter<Flat, FlatDto>(Configure(cfg =>
        {
            cfg.Internal().Mappers.Add(new UnusedMapper());
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        }));

    public class Plain
    {
        public int Value { get; set; }
    }

    public class PlainDto
    {
        public PlainDto()
        {
        }

        public PlainDto(int value) => Value = value;
        public int Value { get; set; }
    }

    public class PlainCtorDto(int value)
    {
        public int Value { get; } = value;
    }

    public class PlainPathDto
    {
        public PlainDto Holder { get; set; }
    }

    public class PlainTypeConverter : ITypeConverter<Plain, PlainDto>
    {
        public PlainDto Convert(Plain source, PlainDto destination, ResolutionContext context) => new();
    }

    public class PlainResolver : IValueResolver<Plain, PlainDto, int>
    {
        public int Resolve(Plain source, PlainDto destination, int destMember, ResolutionContext context) => source.Value;
    }

    public class PlainMemberResolver : IMemberValueResolver<Plain, PlainDto, int, int>
    {
        public int Resolve(Plain source, PlainDto destination, int sourceMember, int destMember, ResolutionContext context) => sourceMember;
    }

    public class PlainValueConverter : IValueConverter<int, int>
    {
        public int Convert(int sourceMember, ResolutionContext context) => sourceMember;
    }

    public class PlainAction : IMappingAction<Plain, PlainDto>
    {
        public void Process(Plain source, PlainDto destination, ResolutionContext context)
        {
        }
    }

    static void UserCode(IMapperConfigurationExpression cfg, string kind)
    {
        IMappingExpression<Plain, PlainDto> Map() => cfg.CreateMap<Plain, PlainDto>();
        switch (kind)
        {
            case "before map":
                Map().BeforeMap((source, destination, context) => { });
                break;
            case "after map":
                Map().AfterMap((source, destination, context) => { });
                break;
            case "condition":
                Map().ForMember(d => d.Value, o => o.Condition((source, destination, member, destMember, context) => true));
                break;
            case "precondition":
                Map().ForMember(d => d.Value, o => o.PreCondition((source, context) => true));
                break;
            case "ForPath condition":
                cfg.CreateMap<Plain, PlainPathDto>().ForPath(d => d.Holder.Value, o =>
                {
                    o.MapFrom(s => s.Value);
                    o.Condition(parameters => true);
                });
                break;
            case "constructor function":
                Map().ConstructUsing((source, context) => new PlainDto());
                break;
            case "ForCtorParam function":
                cfg.CreateMap<Plain, PlainCtorDto>().ForCtorParam("value", o => o.MapFrom((source, context) => source.Value));
                break;
            case "function converter":
                Map().ConvertUsing((source, destination, context) => new PlainDto());
                break;
            case "class converter":
                Map().ConvertUsing<PlainTypeConverter>();
                break;
            case "function resolver":
                Map().ForMember(d => d.Value, o => o.MapFrom((source, destination, member, context) => source.Value));
                break;
            case "class resolver":
                Map().ForMember(d => d.Value, o => o.MapFrom<PlainResolver>());
                break;
            case "member value resolver":
                Map().ForMember(d => d.Value, o => o.MapFrom<PlainMemberResolver, int>(s => s.Value));
                break;
            case "value converter":
                Map().ForMember(d => d.Value, o => o.ConvertUsing<PlainValueConverter, int>(s => s.Value));
                break;
            case "mapping action":
                Map().AfterMap<PlainAction>();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    // The unrelated map is the one to look at: the map with the user code keeps its counter in any case.
    [Theory]
    [InlineData("before map")]
    [InlineData("after map")]
    [InlineData("condition")]
    [InlineData("precondition")]
    [InlineData("ForPath condition")]
    [InlineData("constructor function")]
    [InlineData("ForCtorParam function")]
    [InlineData("function converter")]
    [InlineData("class converter")]
    [InlineData("function resolver")]
    [InlineData("class resolver")]
    [InlineData("member value resolver")]
    [InlineData("value converter")]
    [InlineData("mapping action")]
    public void User_code_that_receives_the_context_keeps_all_counters(string kind) =>
        ShouldHaveCounter<Flat, FlatDto>(Configure(cfg =>
        {
            UserCode(cfg, kind);
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        }));

    [Fact]
    public void User_code_without_a_context_parameter_keeps_the_elision()
    {
        var configuration = Configure(cfg =>
        {
            cfg.CreateMap<Plain, PlainDto>().MaxDepth(1)
                .ConstructUsing(source => new PlainDto(0))
                .BeforeMap((source, destination) => { })
                .AfterMap((source, destination) => destination.Value++)
                .ForMember(d => d.Value, o =>
                {
                    o.PreCondition((Plain source) => true);
                    o.Condition(source => true);
                    o.MapFrom((source, destination) => source.Value);
                });
            cfg.CreateMap<Plain, PlainPathDto>().ForPath(d => d.Holder.Value, o => o.MapFrom(s => s.Value));
            cfg.CreateMap<Plain, PlainCtorDto>().ConvertUsing((source, destination) => new PlainCtorDto(source.Value));
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        });
        ShouldHaveNoCounter<Flat, FlatDto>(configuration);
        ShouldHaveNoCounter<Plain, PlainDto>(configuration);
        configuration.CreateMapper().Map<PlainDto>(new Plain { Value = 3 }).Value.ShouldBe(4);
    }

    // a runtime feature runs when its map is sealed, so what it adds is not there when the configuration is scanned
    class SealFeature(LambdaExpression beforeMap = null) : IMappingFeature, IRuntimeFeature
    {
        TypeMap _typeMap;

        public void Configure(TypeMap typeMap)
        {
            _typeMap = typeMap;
            typeMap.Features.Set(this);
        }

        public IMappingFeature Reverse() => null;

        public void Seal(IGlobalConfiguration configuration)
        {
            if (beforeMap != null)
            {
                _typeMap.AddBeforeMapAction(beforeMap);
            }
        }
    }

    [Fact]
    public void A_context_mapper_stored_by_a_feature_action_keeps_the_exact_limit_of_an_inner_map()
    {
        var keeper = new Keeper();
        Action<ResolutionContext> keep = context => keeper.Mapper = context.Mapper;
        Expression<Action<ForkHolder, ForkHolderDto, ResolutionContext>> beforeMap = (source, destination, context) => keep(context);
        var mapper = Create(cfg =>
        {
            cfg.CreateMap<ForkHolder, ForkHolderDto>().MaxDepth(1).SetFeature(new SealFeature(beforeMap));
            cfg.CreateMap<Fork, ForkDto>().MaxDepth(5)
                .ForMember(d => d.Left, o => o.MapFrom((source, destination) => source.Left == null ? null : keeper.Mapper.Map<ForkDto>(source.Left)))
                .ForMember(d => d.Right, o => o.Ignore());
        });

        var chain = new Fork();
        for (int i = 1; i < 100; i++)
        {
            chain = new Fork { Left = chain };
        }
        Levels(mapper.Map<ForkHolderDto>(new ForkHolder { Root = chain }).Root, n => n.Left).ShouldBe(5);
    }

    static void Take(object context)
    {
    }

    static readonly Expression<Action<Plain, PlainDto, ResolutionContext>> TakingAction = (source, destination, context) => Take(context);

    [Fact]
    public void A_map_with_a_runtime_feature_keeps_all_counters() =>
        ShouldHaveCounter<Flat, FlatDto>(Configure(cfg =>
        {
            cfg.CreateMap<Plain, PlainDto>().SetFeature(new SealFeature(TakingAction));
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        }));

    // a hand-built lambda can declare the context parameter as a base type or an interface of the context
    static void TakeContextAs(string kind, IMapperConfigurationExpression cfg, Keeper keeper)
    {
        Action<IRuntimeMapper> keep = mapper => keeper.Mapper = mapper;
        Func<IRuntimeMapper, int, int> resolve = (mapper, value) =>
        {
            keeper.Mapper = mapper;
            return value;
        };
        LambdaExpression beforeMap = kind switch
        {
            "IRuntimeMapper action" => (Expression<Action<ForkHolder, ForkHolderDto, IRuntimeMapper>>)((source, destination, context) => keep(context)),
            "object action" => (Expression<Action<ForkHolder, ForkHolderDto, object>>)((source, destination, context) => keep((IRuntimeMapper)context)),
            _ => null
        };
        if (beforeMap != null)
        {
            cfg.Internal().ForAllMaps((typeMap, _) =>
            {
                if (typeMap.SourceType == typeof(ForkHolder))
                {
                    typeMap.AddBeforeMapAction(beforeMap);
                }
            });
            return;
        }
        Expression<Func<ForkHolder, ForkHolderDto, int, IRuntimeMapper, int>> resolver =
            (source, destination, member, context) => resolve(context, source.Mark);
        cfg.Internal().ForAllPropertyMaps(
            propertyMap => propertyMap.TypeMap.SourceType == typeof(ForkHolder) && propertyMap.DestinationName == "Mark",
            (propertyMap, _) => propertyMap.SetResolver(new EFMapper.Execution.FuncResolver(resolver)));
    }

    [Theory]
    [InlineData("IRuntimeMapper action")]
    [InlineData("object action")]
    [InlineData("IRuntimeMapper resolver")]
    public void A_context_parameter_of_a_wider_type_keeps_the_exact_limit_of_an_inner_map(string kind)
    {
        var keeper = new Keeper();
        var mapper = Create(cfg =>
        {
            TakeContextAs(kind, cfg, keeper);
            cfg.CreateMap<ForkHolder, ForkHolderDto>().MaxDepth(1);
            cfg.CreateMap<Fork, ForkDto>().MaxDepth(5)
                .ForMember(d => d.Left, o => o.MapFrom((source, destination) => source.Left == null ? null : keeper.Mapper.Map<ForkDto>(source.Left)))
                .ForMember(d => d.Right, o => o.MapFrom((source, destination) => source.Right == null ? null : keeper.Mapper.Map<ForkDto>(source.Right)));
        });

        var chain = new Fork();
        for (int i = 1; i < 100; i++)
        {
            chain = new Fork { Left = chain };
        }
        Levels(mapper.Map<ForkHolderDto>(new ForkHolder { Root = chain }).Root, n => n.Left).ShouldBe(5);

        var shared = new Fork();
        for (int i = 1; i < 15; i++)
        {
            shared = new Fork { Left = shared, Right = shared };
        }
        Count(mapper.Map<ForkHolderDto>(new ForkHolder { Root = shared }).Root).ShouldBe(31);
    }

    public class Bag
    {
        public List<object> Items { get; set; }
    }

    public class BagDto
    {
        public int Count { get; set; }
    }

    // only the parameters of the user lambda can get the context, not those of a lambda inside it
    [Fact]
    public void A_MapFrom_expression_with_typed_parameters_keeps_the_elision()
    {
        var configuration = Configure(cfg => cfg.CreateMap<Bag, BagDto>().MaxDepth(1)
            .ForMember(d => d.Count, o => o.MapFrom(s => s.Items.Count(item => item != null))));
        ShouldHaveNoCounter<Bag, BagDto>(configuration);
        configuration.CreateMapper().Map<BagDto>(new Bag { Items = [1, null] }).Count.ShouldBe(1);
    }

    // routes on which user code receives the context although no declared parameter shows it

    public class BaseSource
    {
        public string Text { get; set; }
        public Inner In { get; set; }
    }

    public class BaseDestination
    {
        public string Text { get; set; }
        public Inner In { get; set; }
    }

    public class SubSource : BaseSource
    {
    }

    public class SubDestination : BaseDestination
    {
    }

    public class Holder
    {
        public int Value { get; set; }
    }

    public class HolderDto
    {
        public int Value { get; set; }
    }

    public class Any
    {
        object _value;

        public object Value
        {
            get => _value;
            set
            {
                _value = value;
                if (value is IRuntimeMapper mapper)
                {
                    RouteMapper = mapper.ShouldBeOfType<ResolutionContext>().Mapper;
                }
            }
        }
    }

    // only the tests of this class use it, and they do not run in parallel with each other
    static IRuntimeMapper RouteMapper;

    static T Keep<T>(ResolutionContext context, T value)
    {
        RouteMapper = context.Mapper;
        return value;
    }

    static void KeepObject(object context) => RouteMapper = ((ResolutionContext)context).Mapper;

    public class Taker
    {
        public static implicit operator Taker(ResolutionContext context)
        {
            RouteMapper = context.Mapper;
            return new();
        }

        public static int Value(Taker taker, int value) => value;
        public static bool Yes(Taker taker) => true;
    }

    class ConfigureFeature(Action<TypeMap> configure) : IMappingFeature
    {
        public void Configure(TypeMap typeMap) => configure(typeMap);
        public IMappingFeature Reverse() => null;
    }

    class HiddenNode(Expression inner) : Expression
    {
        public override ExpressionType NodeType => ExpressionType.Extension;
        public override Type Type => inner.Type;
        public override bool CanReduce => true;
        public override Expression Reduce() => inner;
        protected override Expression Accept(ExpressionVisitor visitor) => this;
    }

    static Expression KeepCall(Expression value) => Expression.Call(typeof(DepthElisionTests), nameof(Keep), [value.Type],
        EFMapper.Execution.ExpressionBuilder.ContextParameter, value);

    static void OnHolderMember(IMapperConfigurationExpression cfg, Action<PropertyMap> action) =>
        cfg.Internal().ForAllPropertyMaps(p => p.TypeMap.SourceType == typeof(Holder), (p, _) => action(p));

    static void OnTypeMap(IMapperConfigurationExpression cfg, Type source, Action<TypeMap> action) => cfg.Internal().ForAllMaps((typeMap, _) =>
    {
        if (typeMap.SourceType == source)
        {
            action(typeMap);
        }
    });

    static ValueTransformerConfiguration KeepingTransformer()
    {
        var value = Expression.Parameter(typeof(int));
        return new(typeof(int), Expression.Lambda<Func<int, int>>(KeepCall(value), value));
    }

    static void MapDerived(IMapper mapper) => mapper.Map<SubSource, SubDestination>(new SubSource { Text = "x" }, _ => { });

    static void MapBase(IMapper mapper) =>
        mapper.Map<BaseSource, BaseDestination>(new BaseSource { Text = "x", In = new Inner() }, _ => { });

    static void MapHolder(IMapper mapper) => mapper.Map<Holder, HolderDto>(new Holder { Value = 1 }, _ => { });

    static Action<IMapper> Route(string route, IMapperConfigurationExpression cfg)
    {
        switch (route)
        {
            case "replaced CreateMap with Include":
                cfg.CreateMap<BaseSource, BaseDestination>().Include<SubSource, SubDestination>()
                    .AfterMap((source, destination, context) => RouteMapper = context.Mapper);
                cfg.CreateMap<SubSource, SubDestination>();
                cfg.CreateMap<BaseSource, BaseDestination>();
                return MapDerived;
            case "replaced ReverseMap":
                cfg.CreateMap<BaseDestination, BaseSource>().ReverseMap().Include<SubSource, SubDestination>()
                    .BeforeMap((source, destination, context) => RouteMapper = context.Mapper);
                cfg.CreateMap<BaseSource, BaseDestination>();
                cfg.CreateMap<SubSource, SubDestination>();
                return MapDerived;
            case "AddInheritedMap":
                TypeMap replaced = null;
                cfg.CreateMap<BaseSource, BaseDestination>().AfterMap((source, destination, context) => RouteMapper = context.Mapper)
                    .SetFeature(new ConfigureFeature(typeMap => replaced = typeMap));
                cfg.CreateMap<SubSource, SubDestination>().SetFeature(new ConfigureFeature(typeMap => typeMap.AddInheritedMap(replaced)));
                cfg.CreateMap<BaseSource, BaseDestination>();
                return MapDerived;
            case "AddMemberMap":
                TypeMap included = null;
                cfg.CreateMap<Inner, BaseDestination>(MemberList.None);
                cfg.CreateMap<BaseSource, BaseDestination>();
                OnTypeMap(cfg, typeof(Inner), typeMap => included = typeMap);
                OnTypeMap(cfg, typeof(BaseSource), typeMap =>
                {
                    var source = Expression.Parameter(typeof(BaseSource));
                    typeMap.AddMemberMap(new IncludedMember(included,
                        Expression.Lambda(KeepCall(Expression.Property(source, "In")), source)));
                });
                return MapBase;
            case "ForPath destination":
                cfg.CreateMap<BaseSource, BaseDestination>().ForMember(d => d.In, o => o.Ignore()).SetFeature(new ConfigureFeature(typeMap =>
                {
                    var destination = Expression.Parameter(typeof(BaseDestination));
                    var path = Expression.Lambda(Expression.Property(KeepCall(destination), "Text"), destination);
                    typeMap.FindOrCreatePathMapFor(path, new MemberPath([typeof(BaseDestination).GetProperty("Text")]), typeMap)
                        .MapFrom((Expression<Func<BaseSource, string>>)(s => s.Text));
                }));
                return MapBase;
            case "custom expression node":
                var parameter = Expression.Parameter(typeof(BaseSource));
                cfg.CreateMap<BaseSource, BaseDestination>().ForMember(d => d.Text, o => o.MapFrom(
                    Expression.Lambda<Func<BaseSource, string>>(new HiddenNode(KeepCall(Expression.Constant("x"))), parameter)));
                return MapBase;
            case "unrelated parameter type":
                cfg.CreateMap<BaseSource, BaseDestination>();
                OnTypeMap(cfg, typeof(BaseSource), typeMap =>
                {
                    var context = Expression.Parameter(typeof(string));
                    typeMap.AddBeforeMapAction(Expression.Lambda(
                        Expression.Call(typeof(DepthElisionTests), nameof(KeepObject), null, Expression.Convert(context, typeof(object))),
                        Expression.Parameter(typeof(BaseSource)), Expression.Parameter(typeof(BaseDestination)), context));
                });
                return MapBase;
            case "context as the mapped source":
                var outer = Expression.Parameter(typeof(Flat));
                var mapContext = EFMapper.Execution.ExpressionBuilder.ContextMap(new TypePair(typeof(ResolutionContext), typeof(object)),
                    EFMapper.Execution.ExpressionBuilder.ContextParameter, Expression.Default(typeof(object)), null);
                cfg.CreateMap<Flat, Any>().ForMember(d => d.Value, o => o.MapFrom(Expression.Lambda<Func<Flat, object>>(mapContext, outer)));
                return mapper => mapper.Map<Flat, Any>(new Flat(), _ => { });
        }
        var holder = cfg.CreateMap<Holder, HolderDto>();
        holder.MaxDepth(1);
        switch (route)
        {
            case "FuncResolver with a conversion operator":
                OnHolderMember(cfg, p => p.SetResolver(new EFMapper.Execution.FuncResolver(
                    (Expression<Func<Holder, HolderDto, int, Taker, int>>)((s, d, m, t) => Taker.Value(t, s.Value)))));
                break;
            case "condition with a conversion operator":
                OnHolderMember(cfg, p => p.Condition = (Expression<Func<Holder, HolderDto, int, int, Taker, bool>>)((s, d, sm, dm, t) => Taker.Yes(t)));
                break;
            case "member transformer":
                OnHolderMember(cfg, p => p.AddValueTransformation(KeepingTransformer()));
                break;
            case "map transformer":
                holder.ValueTransformers.Add(KeepingTransformer());
                break;
            case "profile transformer":
                cfg.ValueTransformers.Add(KeepingTransformer());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(route));
        }
        return MapHolder;
    }

    [Theory]
    [InlineData("replaced CreateMap with Include")]
    [InlineData("replaced ReverseMap")]
    [InlineData("AddInheritedMap")]
    [InlineData("AddMemberMap")]
    [InlineData("ForPath destination")]
    [InlineData("custom expression node")]
    [InlineData("unrelated parameter type")]
    [InlineData("context as the mapped source")]
    [InlineData("FuncResolver with a conversion operator")]
    [InlineData("condition with a conversion operator")]
    [InlineData("member transformer")]
    [InlineData("map transformer")]
    [InlineData("profile transformer")]
    public void A_context_mapper_taken_on_a_hidden_route_keeps_the_exact_limit(string route)
    {
        RouteMapper = null;
        Action<IMapper> take = null;
        var mapper = Create(cfg =>
        {
            take = Route(route, cfg);
            // Right is ignored, so that the only recursion is the one that goes through the kept mapper
            cfg.CreateMap<Fork, ForkDto>().MaxDepth(5).ForMember(d => d.Right, o => o.Ignore()).ForMember(d => d.Left,
                o => o.MapFrom((source, destination) => source.Left == null ? null : RouteMapper?.Map<ForkDto>(source.Left)));
        });
        take(mapper);
        RouteMapper.ShouldNotBeNull();

        var chain = new Fork();
        for (int i = 1; i < 100; i++)
        {
            chain = new Fork { Left = chain };
        }
        Levels(mapper.Map<ForkDto>(chain), n => n.Left).ShouldBe(6);
    }

    // a value transformer can capture the context in a delegate, which user code calls again later

    public class Leaf
    {
        public int X { get; set; }
    }

    public class SubLeaf : Leaf
    {
    }

    public class Tree
    {
        public Leaf Child { get; set; }
    }

    public class TreeDto
    {
        public Leaf Child { get; set; }
    }

    static Func<Leaf> KeptMap;
    static int Again;

    static Leaf KeepMap(Func<Leaf> map)
    {
        KeptMap = map;
        return map();
    }

    static int MapAgain()
    {
        if (++Again < 100)
        {
            KeptMap?.Invoke();
        }
        return Again;
    }

    static void LeafMap<T>(IMapperConfigurationExpression cfg) where T : Leaf =>
        cfg.CreateMap<T, T>().MaxDepth(5).ForMember(d => d.X, o => o.MapFrom((source, destination) => MapAgain()));

    [Theory]
    [InlineData("MapAtRuntime member")]
    [InlineData("child with Include")]
    [InlineData("profile")]
    public void A_delegate_that_captures_the_context_keeps_the_exact_limit(string kind)
    {
        (KeptMap, Again) = (null, 0);
        var mapper = Create(cfg =>
        {
            if (kind == "profile")
            {
                cfg.ValueTransformers.Add<Leaf>(leaf => KeepMap(() => leaf));
            }
            cfg.CreateMap<Tree, TreeDto>().MaxDepth(5).ForMember(d => d.Child, o =>
            {
                if (kind != "child with Include")
                {
                    o.MapAtRuntime();
                }
                if (kind != "profile")
                {
                    o.AddTransform(leaf => KeepMap(() => leaf));
                }
            });
            if (kind == "child with Include")
            {
                LeafMap<SubLeaf>(cfg);
                cfg.CreateMap<Leaf, Leaf>().MaxDepth(5).Include<SubLeaf, SubLeaf>()
                    .ForMember(d => d.X, o => o.MapFrom((source, destination) => MapAgain()));
            }
            else
            {
                LeafMap<Leaf>(cfg);
            }
        });
        mapper.Map<TreeDto>(new Tree { Child = new Leaf() });
        KeptMap.ShouldNotBeNull();
        // five levels below the root
        Again.ShouldBe(5);
    }

    // what the check of the finished plans itself must see

    [Fact]
    public void Context_use_inside_an_invoked_lambda_keeps_all_counters() =>
        ShouldHaveCounter<Flat, FlatDto>(Configure(cfg =>
        {
            var source = Expression.Parameter(typeof(Plain));
            var invoked = Expression.Invoke(Expression.Lambda<Func<int>>(KeepCall(Expression.Constant(1))));
            cfg.CreateMap<Plain, PlainDto>().ForMember(d => d.Value, o => o.MapFrom(Expression.Lambda<Func<Plain, int>>(invoked, source)));
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        }));

    [Theory]
    [InlineData("instance call")]
    [InlineData("public static library method")]
    [InlineData("non-public static library method")]
    [InlineData("context as a data argument of a listed method")]
    public void A_call_that_is_not_listed_keeps_all_counters(string kind) =>
        ShouldHaveCounter<Flat, FlatDto>(Configure(cfg =>
        {
            cfg.CreateMap<Plain, PlainDto>();
            OnTypeMap(cfg, typeof(Plain), typeMap =>
            {
                var source = Expression.Parameter(typeof(Plain));
                var context = Expression.Parameter(typeof(ResolutionContext));
                var destination = Expression.Parameter(typeof(PlainDto));
                Expression call = kind switch
                {
                    "instance call" => Expression.Call(context, typeof(object).GetMethod(nameof(ToString))),
                    "public static library method" => Expression.Call(
                        typeof(ReflectionHelper).GetMethod(nameof(ReflectionHelper.MapMember)), context,
                        Expression.Constant(typeof(Plain).GetProperty("Value"), typeof(MemberInfo)), source, Expression.Constant(null)),
                    // the method that the library uses to give the context to a mapping action
                    "non-public static library method" => Expression.Call(
                        typeof(MappingExpression<Plain, PlainDto>).BaseType.GetMethod("CallMapAction", BindingFlags.NonPublic | BindingFlags.Static)
                            .MakeGenericMethod(typeof(PlainAction)), source, destination, context),
                    _ => Expression.Call(
                        typeof(ToDynamicMapper).GetMethod("Map", BindingFlags.NonPublic | BindingFlags.Static), context,
                        Expression.Constant(null), Expression.Constant(typeof(object)), context, Expression.Constant(null, typeof(ProfileMap)))
                };
                typeMap.AddBeforeMapAction(Expression.Lambda(call, source, destination, context));
            });
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        }));

    // the map that the feature registers has no plan, and only a check after the features can see it
    class RegisteringFeature : IGlobalFeature, IRuntimeFeature
    {
        public void Configure(IGlobalConfiguration configuration) => configuration.Features.Set((IRuntimeFeature)this);

        public void Seal(IGlobalConfiguration configuration)
        {
            var typeMap = new TypeMap(typeof(Holder), typeof(HolderDto), configuration.GetAllTypeMaps().First().Profile,
                new MappingExpression<Holder, HolderDto>(MemberList.None, false));
            configuration.RegisterTypeMap(typeMap);
        }
    }

    [Fact]
    public void A_map_registered_by_a_configuration_feature_keeps_all_counters() =>
        ShouldHaveCounter<Flat, FlatDto>(Configure(cfg =>
        {
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
            cfg.SetFeature(new RegisteringFeature());
        }));

    [Fact]
    public void A_map_that_keeps_its_counter_uses_the_nested_plan_without_one()
    {
        var configuration = Configure(cfg =>
        {
            cfg.CreateMap<Branch, BranchDto>().MaxDepth(5);
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        });
        Calls(configuration, typeof(Branch), typeof(BranchDto)).Count(call => call == "IncrementTypeDepth").ShouldBe(1);
    }

    public class Branch
    {
        public Branch Next { get; set; }
        public Flat Child { get; set; }
    }

    public class BranchDto
    {
        public BranchDto Next { get; set; }
        public FlatDto Child { get; set; }
    }

    // CallMapAction is not on the list, because it gives the context to a mapping action
    [Fact]
    public void The_listed_static_methods_are_the_library_methods_that_take_the_context()
    {
        var library = typeof(MapperConfiguration).Assembly;
        var listed = (IEnumerable<MethodInfo>)library.GetType("EFMapper.Execution.DepthElision", true)
            .GetField("LibraryMethods", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        var existing = library.GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly))
            .Where(method => method.Name != "CallMapAction" && method.GetParameters().Any(p =>
                (p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType) == typeof(ResolutionContext)));
        listed.Select(Name).ShouldBe(existing.Select(Name), ignoreOrder: true);

        static string Name(MethodInfo method) => method.DeclaringType.FullName + "." + method.Name;
    }

    // ordinary configurations, in which an unrelated map keeps the gain

    public class Loose
    {
        public object Value { get; set; }
    }

    public class LooseDto
    {
        public object Value { get; set; }
    }

    [Theory]
    [InlineData("typed MapFrom and AfterMap")]
    [InlineData("ForAllMembers condition")]
    [InlineData("non-generic MapFrom")]
    [InlineData("non-generic AfterMap")]
    [InlineData("ForAllMaps AfterMap")]
    [InlineData("source of type object")]
    [InlineData("member of type object with a condition")]
    public void An_ordinary_configuration_keeps_the_elision(string kind) =>
        ShouldHaveNoCounter<Flat, FlatDto>(Configure(cfg =>
        {
            switch (kind)
            {
                case "typed MapFrom and AfterMap":
                    cfg.CreateMap<Plain, PlainDto>().ForMember(d => d.Value, o => o.MapFrom(s => s.Value))
                        .AfterMap((source, destination) => destination.Value++);
                    break;
                case "ForAllMembers condition":
                    cfg.CreateMap<Plain, PlainDto>().ForAllMembers(o => o.Condition((source, destination, member) => member != null));
                    break;
                case "non-generic MapFrom":
                    cfg.CreateMap(typeof(Plain), typeof(PlainDto)).ForMember("Value", o => o.MapFrom("Value"));
                    break;
                case "non-generic AfterMap":
                    cfg.CreateMap(typeof(Plain), typeof(PlainDto)).AfterMap((source, destination) => source.ToString());
                    break;
                case "ForAllMaps AfterMap":
                    cfg.CreateMap<Plain, PlainDto>();
                    cfg.Internal().ForAllMaps((_, map) => map.AfterMap((source, destination) => source.ToString()));
                    break;
                case "source of type object":
                    cfg.CreateMap<object, PlainDto>().ForMember(d => d.Value, o => o.MapFrom(s => s.GetHashCode()));
                    break;
                case "member of type object with a condition":
                    cfg.CreateMap<Loose, LooseDto>().ForMember(d => d.Value, o => o.Condition((source, destination, member) => member != null));
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
            cfg.CreateMap<Flat, FlatDto>().MaxDepth(1);
        }));

    // the check reads the plans recursively, and must not need more stack than the build itself
    [Fact]
    public void A_very_deep_mapping_expression_builds_and_maps_on_a_small_stack()
    {
        var source = Expression.Parameter(typeof(Flat));
        Expression body = Expression.Property(source, "Value");
        for (int i = 0; i < 10_000; i++)
        {
            body = Expression.Add(body, Expression.Constant(1));
        }
        var lambda = Expression.Lambda<Func<Flat, int>>(body, source);
        int mapped = 0;
        Exception error = null;
        var thread = new Thread(() =>
        {
            try
            {
                mapped = Create(cfg => cfg.CreateMap<Flat, FlatDto>().MaxDepth(3).ForMember(d => d.Value, o => o.MapFrom(lambda)))
                    .Map<FlatDto>(new Flat { Value = 1 }).Value;
            }
            catch (Exception exception)
            {
                error = exception;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        error.ShouldBeNull();
        mapped.ShouldBe(10_001);
    }
}
