using System.Runtime.CompilerServices;
namespace EFMapper;
/// <summary>
/// Context information regarding resolution of a destination value
/// </summary>
public sealed class ResolutionContext : IRuntimeMapper
{
    private Dictionary<ContextCacheKey, object> _instanceCache;
    private DepthSlot _depths, _lastDepth;
    private readonly Mapper _mapper;
    private readonly IMappingOperationOptions _options;
    internal ResolutionContext(Mapper mapper, IMappingOperationOptions options = null)
    {
        _mapper = mapper;
        _options = options;
    }
    /// <summary>
    /// The state passed in the options of the Map call.
    /// Mutually exclusive with <see cref="Items"/> per Map call.
    /// </summary>
    public object State => _options?.State;
    /// <summary>
    /// The items passed in the options of the Map call.
    /// Mutually exclusive with <see cref="State"/> per Map call.
    /// </summary>
    public Dictionary<string, object> Items
    {
        get
        {
            if (_options == null)
            {
                ThrowInvalidMap();
            }
            return _options.Items;
        }
    }
    /// <summary>
    /// The items passed in the options of the Map call. Returns false when no context was passed.
    /// </summary>
    public bool TryGetItems(out Dictionary<string, object> items) => (items = _options?.Items) != null;
    /// <summary>
    /// Current mapper
    /// </summary>
    public IRuntimeMapper Mapper => this;
    /// <summary>
    /// Instance cache for resolving circular references
    /// </summary>
    public Dictionary<ContextCacheKey, object> InstanceCache
    {
        get
        {
            CheckDefault();
            return _instanceCache ??= [];
        }
    }
    TDestination IMapperBase.Map<TDestination>(object source) => ((IMapperBase)this).Map(source, default(TDestination));
    TDestination IMapperBase.Map<TSource, TDestination>(TSource source) => _mapper.MapCore(source, default(TDestination), this);
    TDestination IMapperBase.Map<TSource, TDestination>(TSource source, TDestination destination) => _mapper.MapCore(source, destination, this);
    object IMapperBase.Map(object source, Type sourceType, Type destinationType) => _mapper.MapCore(source, (object)null, this, sourceType, destinationType);
    object IMapperBase.Map(object source, object destination, Type sourceType, Type destinationType) => _mapper.MapCore(source, destination, this, sourceType, destinationType);
    internal object CreateInstance(Type type) => ServiceCtor()(type) ?? throw new EFMapperMappingException("Cannot create an instance of type " + type);
    private Func<Type, object> ServiceCtor() => _options?.ServiceCtor ?? _mapper.ServiceCtor;
    internal object GetDestination(object source, Type destinationType) => InstanceCache.GetValueOrDefault(new(source, destinationType));
    internal void CacheDestination(object source, Type destinationType, object destination) => InstanceCache[new(source, destinationType)] = destination;
    internal void IncrementTypeDepth(TypeMap typeMap)
    {
        // defensive: the emitted plan always calls OverTypeDepth first, which creates the slot
        (FindDepth(typeMap.Types) ?? throw new KeyNotFoundException()).Depth++;
    }
    internal void DecrementTypeDepth(TypeMap typeMap)
    {
        (FindDepth(typeMap.Types) ?? throw new KeyNotFoundException()).Depth--;
    }
    internal bool OverTypeDepth(TypeMap typeMap)
    {
        return (FindDepth(typeMap.Types) ?? AddDepth(typeMap.Types)).Depth > typeMap.MaxDepth;
    }
    // A map asks for its own pair again and again. Links never change, so custom code that maps in parallel cannot make a ring of them.
    private DepthSlot FindDepth(TypePair types)
    {
        CheckDefault();
        var slot = _lastDepth;
        if (slot?.Types == types)
        {
            return slot;
        }
        for (slot = _depths; slot != null && slot.Types != types; slot = slot.Next) ;
        if (slot != null)
        {
            _lastDepth = slot;
        }
        return slot;
    }
    private DepthSlot AddDepth(TypePair types) => _lastDepth = _depths = new(types, _depths);
    private sealed class DepthSlot(TypePair types, DepthSlot next)
    {
        public readonly TypePair Types = types;
        public readonly DepthSlot Next = next;
        public int Depth = 1;
    }
    internal bool IsDefault => this == _mapper.DefaultContext;
    internal static void CheckContext(ref ResolutionContext resolutionContext)
    {
        if (resolutionContext.IsDefault)
        {
            resolutionContext = new(resolutionContext._mapper);
        }
    }
    internal TDestination MapInternal<TSource, TDestination>(TSource source, TDestination destination, MemberMap memberMap) =>
        _mapper.MapCore(source, destination, this, memberMap: memberMap);
    internal object Map(object source, object destination, Type sourceType, Type destinationType, MemberMap memberMap) =>
        _mapper.MapCore(source, destination, this, sourceType, destinationType, memberMap);
    private void CheckDefault()
    {
        if (IsDefault)
        {
            ThrowInvalidMap();
        }
    }
    private static void ThrowInvalidMap() => throw new InvalidOperationException("Context.Items are only available when using a Map overload that takes Action<IMappingOperationOptions>! Consider using Context.TryGetItems instead.");
}
public readonly record struct ContextCacheKey(object Source, Type DestinationType)
{
    public override int GetHashCode() => HashCode.Combine(DestinationType, RuntimeHelpers.GetHashCode(Source));
    public bool Equals(ContextCacheKey other) => DestinationType == other.DestinationType && Source == other.Source;
}