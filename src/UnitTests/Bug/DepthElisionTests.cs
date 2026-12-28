using System.Linq.Expressions;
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

    [Fact]
    public void A_map_with_a_runtime_feature_keeps_all_counters() =>
        ShouldHaveCounter<Flat, FlatDto>(Configure(cfg =>
        {
            cfg.CreateMap<Plain, PlainDto>().SetFeature(new SealFeature());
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
}
