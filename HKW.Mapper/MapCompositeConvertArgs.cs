namespace HKW.Mapper;

/// <summary>
/// 复合转换参数
/// </summary>
public readonly struct MapCompositeConvertArgs
{
    /// <summary>
    /// 初始化复合转换参数
    /// </summary>
    /// <param name="source">源对象</param>
    /// <param name="target">目标对象</param>
    /// <param name="sourcePropertyName">源属性名</param>
    /// <param name="targetPropertyNames">目标属性名</param>
    public MapCompositeConvertArgs(
        object source,
        object target,
        string sourcePropertyName,
        string[] targetPropertyNames
    )
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        Target = target ?? throw new ArgumentNullException(nameof(target));
        SourcePropertyName = sourcePropertyName
            ?? throw new ArgumentNullException(nameof(sourcePropertyName));
        TargetPropertyNames = targetPropertyNames
            ?? throw new ArgumentNullException(nameof(targetPropertyNames));
    }

    /// <summary>
    /// 源对象
    /// </summary>
    public object Source { get; }

    /// <summary>
    /// 目标对象
    /// </summary>
    public object Target { get; }

    /// <summary>
    /// 源属性名
    /// </summary>
    public string SourcePropertyName { get; }

    /// <summary>
    /// 目标属性名
    /// </summary>
    public string[] TargetPropertyNames { get; }
}

/// <summary>
/// 强类型复合转换参数, 避免值类型源或目标对象发生装箱分配
/// </summary>
/// <typeparam name="TSource">源对象类型</typeparam>
/// <typeparam name="TTarget">目标对象类型</typeparam>
public readonly struct MapCompositeConvertArgs<TSource, TTarget>
{
    /// <summary>
    /// 初始化强类型复合转换参数
    /// </summary>
    /// <param name="source">源对象</param>
    /// <param name="target">目标对象</param>
    /// <param name="sourcePropertyName">源属性名</param>
    /// <param name="targetPropertyNames">目标属性名</param>
    public MapCompositeConvertArgs(
        TSource source,
        TTarget target,
        string sourcePropertyName,
        string[] targetPropertyNames
    )
    {
        if (default(TSource) is null && source is null)
            throw new ArgumentNullException(nameof(source));
        if (default(TTarget) is null && target is null)
            throw new ArgumentNullException(nameof(target));
        Source = source;
        Target = target;
        SourcePropertyName = sourcePropertyName
            ?? throw new ArgumentNullException(nameof(sourcePropertyName));
        TargetPropertyNames = targetPropertyNames
            ?? throw new ArgumentNullException(nameof(targetPropertyNames));
    }

    /// <summary>
    /// 源对象
    /// </summary>
    public TSource Source { get; }

    /// <summary>
    /// 目标对象
    /// </summary>
    public TTarget Target { get; }

    /// <summary>
    /// 源属性名
    /// </summary>
    public string SourcePropertyName { get; }

    /// <summary>
    /// 目标属性名
    /// </summary>
    public string[] TargetPropertyNames { get; }
}
