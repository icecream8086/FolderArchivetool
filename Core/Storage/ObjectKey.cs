using System;

namespace FolderArchiver;

/// 逻辑对象 key（已去掉 URL / 桶 / prefix）：非空、无首斜杠、无 NUL。
/// 只能经 Parse 或 IObjectStore.ResolveKey 构造；卷后缀用 Append。
public readonly record struct ObjectKey
{
    public string Value { get; }
    private ObjectKey(string value) => Value = value;

    public static ObjectKey Parse(string? logicalKey)
    {
        var v = (logicalKey ?? "").TrimStart('/');
        if (v.Length == 0)
            throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.needKey")));
        if (v.IndexOf('\0') >= 0)
            throw new JobException(new JobError(JobErrorKind.InvalidRequest, I18n.T("e.badKey", logicalKey ?? "")));
        return new ObjectKey(v);
    }

    public ObjectKey Append(string suffix) => new(Value + suffix);
    public override string ToString() => Value;
}
