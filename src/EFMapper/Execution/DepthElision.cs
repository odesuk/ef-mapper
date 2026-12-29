namespace EFMapper.Execution;
using Internal.Mappers;
using System.Runtime.CompilerServices;
using static ExpressionBuilder;

// A map with MaxDepth that cannot reach its own ResolutionContext again runs without the depth counter.
// The counter guards against deep and shared input (CVE-2026-32933), so every doubt keeps it.
internal static class DepthElision
{
    static readonly MethodInfo CheckContextMethod = typeof(ResolutionContext).GetStaticMethod(nameof(ResolutionContext.CheckContext));
    static readonly MethodInfo OverTypeDepthMethod = typeof(ResolutionContext).GetInstanceMethod(nameof(ResolutionContext.OverTypeDepth));
    static readonly MethodInfo IncTypeDepthMethod = typeof(ResolutionContext).GetInstanceMethod(nameof(ResolutionContext.IncrementTypeDepth));
    static readonly MethodInfo DecTypeDepthMethod = typeof(ResolutionContext).GetInstanceMethod(nameof(ResolutionContext.DecrementTypeDepth));
    // the calls that the library itself puts on the context; none of them gives it to user code
    static readonly HashSet<MethodInfo> LibraryCalls = [OverTypeDepthMethod, IncTypeDepthMethod, DecTypeDepthMethod,
        typeof(ResolutionContext).GetInstanceMethod(nameof(ResolutionContext.GetDestination)),
        typeof(ResolutionContext).GetInstanceMethod(nameof(ResolutionContext.CacheDestination))];
    static readonly MethodInfo MapInternalMethod = typeof(ResolutionContext).GetInstanceMethod(nameof(ResolutionContext.MapInternal));
    // the static methods that take the context: CheckContext and the built-in mappers
    static readonly HashSet<MethodInfo> LibraryMethods = [CheckContextMethod, CollectionMapper.ArrayMapper.MapMultidimensionalMethod,
        FromDynamicMapper.MapMethodInfo, FromStringDictionaryMapper.MapDynamicMethod, ToDynamicMapper.MapMethodInfo];

    // Runs on the finished plans, because only they show everything that gets the context.
    // Accepted limit: it covers only the plans of this configuration run with contexts of this configuration.
    public static void Apply(IReadOnlyCollection<TypeMap> typeMaps)
    {
        var escape = new EscapeFinder();
        foreach (var typeMap in typeMaps)
        {
            if (typeMap.MapExpression == null || escape.IsIn(typeMap.MapExpression))
            {
                return;
            }
        }
        var plans = new Plans(typeMaps);
        try
        {
            foreach (var typeMap in typeMaps)
            {
                typeMap.MapExpression = plans.Rewrite(typeMap.MapExpression);
            }
        }
        catch (InsufficientExecutionStackException)
        {
            // the plans that are left keep their counters
        }
    }

    static bool IsPlanCall(InvocationExpression node, int argument) => node.Arguments[argument] == ContextParameter &&
        node.Expression is LambdaExpression lambda && lambda.Parameters[argument] == ContextParameter;

    abstract class ContextVisitor : ExpressionVisitor
    {
        readonly HashSet<LambdaExpression> _visited = [];

        public bool Found { get; protected set; }

        public bool IsIn(LambdaExpression lambda)
        {
            VisitBody(lambda);
            return Found;
        }

        public bool IsIn(Expression expression)
        {
            Visit(expression);
            return Found;
        }

        // a node of another library can hide what it contains, and a tree that is too deep for the stack cannot be read
        public override Expression Visit(Expression node)
        {
            if (node != null && (node.GetType().Assembly != typeof(Expression).Assembly || !RuntimeHelpers.TryEnsureSufficientExecutionStack()))
            {
                Found = true;
                return node;
            }
            return Found ? node : base.Visit(node);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found |= node.Type == typeof(ResolutionContext);
            return node;
        }

        // the body only, because a declared parameter is not a use
        protected void VisitBody(LambdaExpression lambda)
        {
            if (_visited.Add(lambda))
            {
                Visit(lambda.Body);
            }
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            VisitBody(node);
            return node;
        }

        protected override Expression VisitInvocation(InvocationExpression node)
        {
            if (node.Expression is LambdaExpression lambda)
            {
                VisitBody(lambda);
            }
            else
            {
                Visit(node.Expression);
            }
            for (int i = 0; i < node.Arguments.Count; i++)
            {
                // the plan of a nested map takes the context as its own parameter; its body decides
                if (!IsPlanCall(node, i))
                {
                    Visit(node.Arguments[i]);
                }
            }
            return node;
        }
    }

    // any use of the context
    class UseFinder : ContextVisitor;

    // any use of the context that is not on the list of the library
    class EscapeFinder : ContextVisitor
    {
        // a delegate that captures the context can run later, so there every use is an escape
        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            Found |= new UseFinder().IsIn(node);
            return node;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Object == ContextParameter && IsLibraryCall(node.Method))
            {
                Visit(node.Arguments);
                return node;
            }
            if (node.Object != null || !LibraryMethods.Contains(node.Method))
            {
                return base.VisitMethodCall(node);
            }
            var parameters = node.Method.GetParameters();
            for (int i = 0; i < parameters.Length; i++)
            {
                // the context itself can also be the source to map, and that is an escape
                if (node.Arguments[i] != ContextParameter || !IsContext(parameters[i].ParameterType))
                {
                    Visit(node.Arguments[i]);
                }
            }
            return node;
        }

        static bool IsContext(Type type) => (type.IsByRef ? type.GetElementType() : type) == typeof(ResolutionContext);

        static bool IsLibraryCall(MethodInfo method) => LibraryCalls.Contains(method) ||
            method.IsGenericMethod && method.GetGenericMethodDefinition() == MapInternalMethod;
    }

    class Plans(IReadOnlyCollection<TypeMap> typeMaps)
    {
        readonly Dictionary<LambdaExpression, TypeMap> _typeMaps = Index(typeMaps);
        readonly Dictionary<LambdaExpression, LambdaExpression> _rewritten = [];

        static Dictionary<LambdaExpression, TypeMap> Index(IReadOnlyCollection<TypeMap> typeMaps)
        {
            Dictionary<LambdaExpression, TypeMap> index = new(typeMaps.Count);
            foreach (var typeMap in typeMaps)
            {
                index[typeMap.MapExpression] = typeMap; // projections share one empty plan
            }
            return index;
        }

        // The plans it invokes first. A cycle of maps always goes through MapInternal, so this ends.
        public LambdaExpression Rewrite(LambdaExpression plan)
        {
            if (_rewritten.TryGetValue(plan, out var rewritten))
            {
                return rewritten;
            }
            if (!_typeMaps.TryGetValue(plan, out var typeMap))
            {
                return plan;
            }
            rewritten = plan;
            var removed = typeMap.MaxDepth > 0 && !typeMap.PreserveReferences ? new Rewriter(this, typeMap).Visit(plan.Body) : null;
            var body = removed == null || new UseFinder().IsIn(removed) ? new Rewriter(this, null).Visit(plan.Body) : removed;
            if (body != plan.Body)
            {
                rewritten = Expression.Lambda(plan.Type, body, plan.Parameters);
            }
            return _rewritten[plan] = rewritten;
        }
    }

    // Replaces the invoked plans and, for a given map, removes its counter. A call that is not recognized stays.
    class Rewriter(Plans plans, TypeMap typeMap) : ExpressionVisitor
    {
        bool _counted;

        public override Expression Visit(Expression node)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
            return base.Visit(node);
        }

        protected override Expression VisitLambda<T>(Expression<T> node) => node;

        protected override Expression VisitInvocation(InvocationExpression node) => node.Expression is LambdaExpression lambda ?
            node.Update(plans.Rewrite(lambda), Visit(node.Arguments)) :
            base.VisitInvocation(node);

        protected override Expression VisitTry(TryExpression node)
        {
            if (node is not { Handlers.Count: 0, Fault: null, Finally: MethodCallExpression decrement } ||
                !IsCounterCall(decrement, DecTypeDepthMethod))
            {
                return base.VisitTry(node);
            }
            _counted = true;
            var body = Visit(node.Body);
            _counted = false;
            return body;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (typeMap == null)
            {
                return base.VisitMethodCall(node);
            }
            if (node.Method == CheckContextMethod || IsCounterCall(node, IncTypeDepthMethod))
            {
                return Empty;
            }
            // the count of a map that cannot recurse is 1 before its own increment and 2 after it
            if (IsCounterCall(node, OverTypeDepthMethod))
            {
                return Constant(_counted && typeMap.MaxDepth < 2);
            }
            return base.VisitMethodCall(node);
        }

        // an inherited member can count against its base map, and that is not the counter of this map
        bool IsCounterCall(MethodCallExpression call, MethodInfo method) => typeMap != null && call.Method == method &&
            call.Object == ContextParameter && call.Arguments[0] is ConstantExpression { Value: var value } && value == typeMap;
    }
}
