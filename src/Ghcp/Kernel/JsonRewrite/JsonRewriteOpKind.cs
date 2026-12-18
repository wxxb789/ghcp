namespace Ghcp.Kernel.JsonRewrite;

public enum JsonRewriteOpKind
{
    SetAtPath,
    RemoveAtPath,
    RenameKey,
    ProjectObject,
    RemoveArrayElementsWhere,
    ReplaceSubtree,
    RewriteString,
    ClampNumber,
    HeaderSet,
    HeaderRemove,
}
