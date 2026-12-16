using System.Linq.Expressions;

namespace EFMapper.UnitTests.Bug;

// Pins the shape of the MaxDepth plan without injecting exceptions (CVE-2026-32933): the increment sits
// before the try, and the try has only a finally that decrements. With the increment inside the try,
// a failure before it would still run the decrement and lower the counter below its true value.
public class DepthCounterPlanShape
{
    public class Node
    {
        public Node Next { get; set; }
    }

    public class NodeDto
    {
        public NodeDto Next { get; set; }
    }

    const string Increment = "IncrementTypeDepth", Decrement = "DecrementTypeDepth"; // internal members: no nameof

    static bool IsCall(Expression e, string name) => e is MethodCallExpression call && call.Method.Name == name;

    class Finder : ExpressionVisitor
    {
        public readonly List<(TryExpression Try, int TryIndex, int IncrementIndex)> Tries = [];
        public readonly List<string> Calls = [];

        public static List<string> CallsIn(Expression e)
        {
            var finder = new Finder();
            finder.Visit(e);
            return finder.Calls;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            Calls.Add(node.Method.Name);
            return base.VisitMethodCall(node);
        }

        protected override Expression VisitBlock(BlockExpression node)
        {
            var index = node.Expressions.ToList().FindIndex(e => e is TryExpression t && IsCall(t.Finally, Decrement));
            if (index >= 0)
            {
                var increment = node.Expressions.ToList().FindIndex(e => IsCall(e, Increment));
                Tries.Add(((TryExpression)node.Expressions[index], index, increment));
            }
            return base.VisitBlock(node);
        }
    }

    [Fact]
    public void The_increment_precedes_a_try_whose_only_clause_is_the_decrementing_finally()
    {
        var config = new MapperConfiguration(cfg => cfg.CreateMap<Node, NodeDto>().MaxDepth(5));
        var finder = new Finder();
        finder.Visit(config.BuildExecutionPlan(typeof(Node), typeof(NodeDto)));
        var (tryExpression, tryIndex, incrementIndex) = finder.Tries.ShouldHaveSingleItem();
        tryExpression.Handlers.ShouldBeEmpty();
        tryExpression.Fault.ShouldBeNull();
        Finder.CallsIn(tryExpression.Body).ShouldNotContain(Increment);
        incrementIndex.ShouldBeGreaterThanOrEqualTo(0, "no IncrementTypeDepth call beside the try");
        incrementIndex.ShouldBeLessThan(tryIndex);
    }
}
