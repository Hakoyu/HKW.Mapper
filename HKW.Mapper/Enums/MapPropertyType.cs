namespace HKW.Mapper;

/// <summary>
/// 属性映射类型
/// </summary>
public enum MapPropertyType
{
    /// <summary>
    /// 默认操作, 会自动使用 <see cref="ICloneable"/>, 并在直接映射引用类型时报告错误
    /// </summary>
    None,

    /// <summary>
    /// 强制映射引用类型 (直接复制对象引用)
    /// </summary>
    Reference,

    /// <summary>
    /// 使用自身构造创建新对象
    /// <para>例如: <c>source.List = new(target.List)</c></para>
    /// </summary>
    ConstructFromSelf,

    /// <summary>
    /// 显式使用已声明的嵌套对象映射递归映射单对象成员
    /// </summary>
    Nested,
}
