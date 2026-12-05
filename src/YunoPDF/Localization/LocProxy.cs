using System.ComponentModel;

namespace YunoPDF.Localization;

/// <summary>
/// 给 XAML 用的本地化代理。
///
/// <para><b>用法</b></para>
/// <code>Text="{Binding [tool.pen], Source={x:Static loc:Loc.Proxy}}"</code>
///
/// <para><b>为什么用索引器绑定</b></para>
/// 语言切换必须让所有已渲染的文本立刻更新。索引器绑定只有一个属性路径 <c>Item[]</c>，
/// 切换语言时对 <c>Item[]</c> 发一次 PropertyChanged，全部绑定一起刷新，
/// 比给每个键注册一条通知简单得多，也不必重建窗口。
/// </summary>
public sealed class LocProxy : INotifyPropertyChanged
{
    internal LocProxy()
    {
        Loc.Changed += RaiseAll;
    }

    /// <summary>
    /// 通知所有绑定重新取值。
    ///
    /// <para>为什么发三种名字：索引器绑定在不同绑定引擎里认的名字并不一样 ——
    /// 编译绑定认 <c>Item[]</c>，反射绑定认索引器属性名 <c>Item</c>，
    /// 而空字符串表示"所有属性都变了"。三个一起发最省心，
    /// 曾经只发 <c>Item[]</c>，结果 `Caption` 在切语言后仍是旧文案。</para>
    /// </summary>
    private void RaiseAll()
    {
        var handler = PropertyChanged;
        if (handler is null) return;
        handler(this, new PropertyChangedEventArgs("Item[]"));
        handler(this, new PropertyChangedEventArgs("Item"));
        handler(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <summary>按键取文案。</summary>
    public string this[string key] => Loc.T(key);

    public event PropertyChangedEventHandler? PropertyChanged;
}
