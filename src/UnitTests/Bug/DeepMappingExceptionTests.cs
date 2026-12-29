namespace EFMapper.UnitTests.Bug;

// An exception at the end of a deep chain passes every level. It must reach the caller, a stack overflow would end the process.
public class DeepMappingExceptionTests
{
    const int Depth = 400;
    const int TooDeep = 100_000;

    public class Node { public string Value { get; set; } public Node Next { get; set; } }
    public class NodeDto { public int Value { get; set; } public NodeDto Next { get; set; } }

    public class Tree { public string Value { get; set; } public List<Tree> Children { get; set; } }
    public class TreeDto { public int Value { get; set; } public List<TreeDto> Children { get; set; } }

    public record Link(string Value, Link Next);
    public record LinkDto(int Value, LinkDto Next);

    static List<Exception> Failure<TSource, TDestination>(TSource source, bool createMap = true)
    {
        var mapper = new MapperConfiguration(c =>
        {
            if (createMap)
            {
                c.CreateMap<TSource, TDestination>().MaxDepth(TooDeep + 1);
            }
        }).CreateMapper();
        return Chain(() => mapper.Map<TDestination>(source));
    }

    static List<Exception> Chain(Action map)
    {
        Exception error = null;
        // the size of the stack must not depend on the test runner
        var thread = new Thread(() =>
        {
            try
            {
                map();
            }
            catch (Exception e)
            {
                error = e;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        var chain = new List<Exception>();
        for (; error != null; error = error.InnerException)
        {
            chain.Add(error);
        }
        return chain;
    }

    static void ShouldHaveOneErrorForEachLevel(List<Exception> chain, int errorsPerLevel)
    {
        chain[^1].ShouldBeOfType<FormatException>();
        chain.Count(e => e is EFMapperMappingException).ShouldBe(chain.Count - 1);
        chain.Count.ShouldBe(Depth * errorsPerLevel);
    }

    public class Job { public EFMapperMappingException Error { get; set; } public string Name { get; set; } }
    public class JobDto { public EFMapperMappingException Error { get; set; } public string Name { get; set; } }
    public record JobRecord(EFMapperMappingException Error, string Name);

    [Fact]
    public void A_mapped_value_of_the_exception_type_is_not_thrown()
    {
        var mapper = new MapperConfiguration(c => { c.CreateMap<Job, JobDto>(); c.CreateMap<Job, JobRecord>(); }).CreateMapper();
        var job = new Job { Error = new EFMapperMappingException("a value"), Name = "n" };
        var dto = mapper.Map<JobDto>(job);
        (dto.Error, dto.Name).ShouldBe((job.Error, "n"));
        mapper.Map<JobRecord>(job).ShouldBe(new JobRecord(job.Error, "n"));
    }

    [Fact]
    public void An_error_is_not_thrown_again_when_a_plan_runs_in_a_loop()
    {
        var plan = new MapperConfiguration(c => c.CreateMap<Node, NodeDto>().MaxDepth(1)).BuildExecutionPlan(typeof(Node), typeof(NodeDto));
        var context = Expression.Parameter(typeof(ResolutionContext));
        var nodes = Expression.Parameter(typeof(Node[]));
        var results = Expression.Parameter(typeof(List<string>));
        var index = Expression.Variable(typeof(int));
        var end = Expression.Label();
        var add = typeof(List<string>).GetMethod("Add");
        var mapped = Expression.Invoke(plan, Expression.ArrayIndex(nodes, index), Expression.Constant(null, typeof(NodeDto)), context);
        var body = Expression.TryCatch(
            Expression.Block(typeof(void), Expression.Call(results, add, Expression.Call(Expression.Property(mapped, "Value"), typeof(int).GetMethod("ToString", Type.EmptyTypes)))),
            Expression.Catch(typeof(EFMapperMappingException), Expression.Block(typeof(void), Expression.Call(results, add, Expression.Constant("error")))));
        var loop = Expression.Loop(Expression.IfThenElse(Expression.LessThan(index, Expression.ArrayLength(nodes)),
            Expression.Block(body, Expression.PreIncrementAssign(index)), Expression.Break(end)), end);
        var run = Expression.Lambda<Action<Node[], List<string>, ResolutionContext>>(Expression.Block([index], loop), nodes, results, context).Compile();
        var log = new List<string>();
        var configuration = new MapperConfiguration(c => { });
        var newContext = (ResolutionContext)typeof(ResolutionContext).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single().Invoke([configuration.CreateMapper(), null]);
        run([new() { Value = "1" }, new() { Value = "x" }, new() { Value = "3" }], log, newContext);
        log.ShouldBe(["1", "error", "3"]);
    }

    static Node Nodes(int depth)
    {
        var node = new Node { Value = "x" };
        for (int i = 1; i < depth; i++)
        {
            node = new Node { Value = "1", Next = node };
        }
        return node;
    }

    // no configured map, so a built-in mapper runs at each level
    static Dictionary<string, object> Dictionaries(int depth)
    {
        var dictionary = new Dictionary<string, object> { ["Value"] = "x" };
        for (int i = 1; i < depth; i++)
        {
            dictionary = new() { ["Value"] = "1", ["Next"] = dictionary };
        }
        return dictionary;
    }

    [Fact]
    public void A_member_chain() => ShouldHaveOneErrorForEachLevel([.. Failure<Node, NodeDto>(Nodes(Depth)).Skip(1)], 1);

    [Fact]
    public void A_chain_of_dictionaries() =>
        ShouldHaveOneErrorForEachLevel([.. Failure<Dictionary<string, object>, NodeDto>(Dictionaries(Depth), false).Skip(2)], 1);

    [Fact]
    public void The_exception_of_the_stack_check_is_not_wrapped()
    {
        Failure<Node, NodeDto>(Nodes(TooDeep)).Single().ShouldBeOfType<InsufficientExecutionStackException>();
        Failure<Dictionary<string, object>, NodeDto>(Dictionaries(TooDeep), false).Single().ShouldBeOfType<InsufficientExecutionStackException>();
    }

    [Fact]
    public void A_chain_of_lists()
    {
        var tree = new Tree { Value = "x" };
        for (int i = 1; i < Depth; i++)
        {
            tree = new Tree { Value = "1", Children = [tree] };
        }
        ShouldHaveOneErrorForEachLevel(Failure<Tree, TreeDto>(tree), 2);
    }

    [Fact]
    public void A_chain_of_constructor_parameters()
    {
        var link = new Link("x", null);
        for (int i = 1; i < Depth; i++)
        {
            link = new Link("1", link);
        }
        ShouldHaveOneErrorForEachLevel([.. Failure<Link, LinkDto>(link).Skip(1)], 1);
    }

    public class Holder { public Node Deep { get; set; } public Node Valid { get; set; } }
    public class HolderDto { public NodeDto Valid { get; set; } }

    [Fact]
    public void Each_level_of_a_deep_chain_keeps_its_details()
    {
        var mapper = new MapperConfiguration(c => c.CreateMap<Node, NodeDto>().MaxDepth(TooDeep + 1)).CreateMapper();
        // a chain that is too short to run out of stack shows the expected details
        var shallow = Chain(() => mapper.Map<NodeDto>(Nodes(3)));
        var deep = Chain(() => mapper.Map<NodeDto>(Nodes(Depth)));
        deep.Count.ShouldBe(Depth + 1);
        foreach (var (level, expected) in new[] { (0, 0), (Depth / 2, 0), (Depth - 1, 2) })
        {
            var error = (EFMapperMappingException)deep[level];
            var model = (EFMapperMappingException)shallow[expected];
            error.MemberMap.ShouldBeSameAs(model.MemberMap);
            error.Types.ShouldBe(model.Types);
            error.Message.ShouldBe(model.Message);
            error.InnerException.GetType().ShouldBe(model.InnerException.GetType());
            error.InnerException.Message.ShouldBe(model.InnerException.Message);
        }
    }

    [Fact]
    public void A_deep_mapping_error_that_a_resolver_catches_does_not_change_the_depth_of_the_next_map()
    {
        const int maxDepth = Depth + 100;
        var caught = false;
        var mapper = new MapperConfiguration(c =>
        {
            c.CreateMap<Node, NodeDto>().MaxDepth(maxDepth);
            c.CreateMap<Holder, HolderDto>().ForMember(d => d.Valid, o => o.MapFrom((source, _, _, context) =>
            {
                if (source.Deep != null)
                {
                    try
                    {
                        context.Mapper.Map<NodeDto>(source.Deep);
                    }
                    catch (EFMapperMappingException)
                    {
                        caught = true;
                    }
                }
                return context.Mapper.Map<NodeDto>(source.Valid);
            }));
        }).CreateMapper();
        var valid = Nodes(maxDepth * 2);
        for (var node = valid; node != null; node = node.Next)
        {
            node.Value = "1";
        }
        int Levels(Node deep)
        {
            HolderDto result = null;
            // options give the call its own context, so both maps of the resolver count in it
            Chain(() => result = mapper.Map<HolderDto>(new Holder { Deep = deep, Valid = valid }, _ => { })).ShouldBeEmpty();
            var levels = 0;
            for (var node = result.Valid; node != null; node = node.Next)
            {
                levels++;
            }
            return levels;
        }
        var expected = Levels(null);
        expected.ShouldBeInRange(Depth, maxDepth);
        Levels(Nodes(Depth)).ShouldBe(expected);
        caught.ShouldBeTrue();
    }
}
