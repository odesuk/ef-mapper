namespace EFMapper.Execution;
using static ExpressionBuilder;

// A map with MaxDepth that cannot reach its own ResolutionContext again runs without the depth counter.
// The counter guards against deep and shared input (CVE-2026-32933), so every doubt keeps it.
internal static class DepthElision
{
    static readonly MethodInfo CheckContextMethod = typeof(ResolutionContext).GetStaticMethod(nameof(ResolutionContext.CheckContext));
    static readonly MethodInfo OverTypeDepthMethod = typeof(ResolutionContext).GetInstanceMethod(nameof(ResolutionContext.OverTypeDepth));
    static readonly MethodInfo IncTypeDepthMethod = typeof(ResolutionContext).GetInstanceMethod(nameof(ResolutionContext.IncrementTypeDepth));
    static readonly MethodInfo DecTypeDepthMethod = typeof(ResolutionContext).GetInstanceMethod(nameof(ResolutionContext.DecrementTypeDepth));

    // All or nothing: the given plan, or one with no use of the context at all.
    public static LambdaExpression Apply(IGlobalConfiguration configuration, TypeMap typeMap, LambdaExpression plan)
    {
        if (typeMap.MaxDepth <= 0 || typeMap.PreserveReferences || typeMap.HasTypeConverter ||
            configuration is not MapperConfiguration { KeepsDepthCounters: false })
        {
            return plan;
        }
        var body = new CounterRemover(typeMap).Visit(plan.Body);
        return UsesContext(body) ? plan : Expression.Lambda(plan.Type, body, plan.Parameters);
    }

    // User code that receives a ResolutionContext can keep context.Mapper and start a recursion that only
    // the counter of another map stops. Whatever is not known here counts as receiving it.
    public static bool UserCodeCanReceiveContext(IGlobalConfiguration configuration) =>
        !configuration.GetMappers().All(IsBuiltIn) || configuration.GetAllTypeMaps().Any(MapReceivesContext);

    static bool IsBuiltIn(object instance) => instance.GetType().Assembly == typeof(DepthElision).Assembly;

    static bool MapReceivesContext(TypeMap typeMap) =>
        // a runtime feature runs when its map is sealed, after this scan, and can add an action that takes the context
        typeMap.HasRuntimeFeatures ||
        ReceivesContext(typeMap.CustomCtorFunction) ||
        typeMap.BeforeMapActions.Any(ReceivesContext) ||
        typeMap.AfterMapActions.Any(ReceivesContext) ||
        typeMap.IncludedMembers.Any(ReceivesContext) ||
        ConverterReceivesContext(typeMap.TypeConverter) ||
        typeMap.PropertyMaps.Any(MemberReceivesContext) ||
        typeMap.PathMaps.Any(MemberReceivesContext) ||
        typeMap.ConstructorMap?.CtorParams.Any(MemberReceivesContext) is true;

    static bool MemberReceivesContext(MemberMap memberMap) =>
        ReceivesContext(memberMap.PreCondition) || ReceivesContext(memberMap.Condition) || ResolverReceivesContext(memberMap.Resolver);

    static bool ConverterReceivesContext(TypeConverter converter) => converter switch
    {
        null => false,
        LambdaTypeConverter { Lambda: var lambda } when IsBuiltIn(converter) => ReceivesContext(lambda),
        _ => true
    };

    static bool ResolverReceivesContext(IValueResolver resolver) => resolver switch
    {
        null => false,
        _ when !IsBuiltIn(resolver) => true,
        LambdaValueResolver { Lambda: var lambda } => ReceivesContext(lambda),
        MemberMap or MemberPathResolver => false,
        _ => true // class resolvers and value converters take the context
    };

    // A user lambda can declare the parameter that gets the context as a base type or an interface of it.
    static bool ReceivesContext(LambdaExpression lambda) => lambda != null && UsesContext(lambda.Body, lambda.Parameters);

    static bool UsesContext(Expression expression, IReadOnlyCollection<ParameterExpression> userParameters = null)
    {
        var finder = new ContextFinder(userParameters);
        finder.Visit(expression);
        return finder.Found;
    }

    // Removes the counter of this map. A call that is not recognized stays, and then the plan is not used.
    class CounterRemover(TypeMap typeMap) : ExpressionVisitor
    {
        bool _counted;

        // an invoked lambda is the plan of another map
        protected override Expression VisitLambda<T>(Expression<T> node) => node;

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
        bool IsCounterCall(MethodCallExpression call, MethodInfo method) => call.Method == method &&
            call.Object == ContextParameter && call.Arguments[0] is ConstantExpression { Value: var value } && value == typeMap;
    }

    // A plan has its own parameters and variables of type object, so there only the exact type is the context.
    class ContextFinder(IReadOnlyCollection<ParameterExpression> userParameters) : ExpressionVisitor
    {
        readonly HashSet<LambdaExpression> _visited = [];

        public bool Found { get; private set; }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found |= node.Type == typeof(ResolutionContext) ||
                userParameters?.Contains(node) is true && node.Type.IsAssignableFrom(typeof(ResolutionContext));
            return node;
        }

        // the body only, because a declared parameter is not a use
        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            if (_visited.Add(node))
            {
                Visit(node.Body);
            }
            return node;
        }

        protected override Expression VisitInvocation(InvocationExpression node)
        {
            if (node.Expression is not LambdaExpression lambda)
            {
                return base.VisitInvocation(node);
            }
            Visit(lambda);
            for (int i = 0; i < node.Arguments.Count; i++)
            {
                // the plan of a nested map takes the context as its own parameter; its body decides
                if (node.Arguments[i] != ContextParameter || lambda.Parameters[i] != ContextParameter)
                {
                    Visit(node.Arguments[i]);
                }
            }
            return node;
        }

        protected override Expression VisitExtension(Expression node)
        {
            Found = true;
            return node;
        }
    }
}
