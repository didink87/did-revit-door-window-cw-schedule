using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace DwcSchedule.Revit.Build;

/// <summary>
/// Marks the assemblies and assembly views the add-in made. A copy inherits the mark, so it only counts on the element
/// whose UniqueId it names. A legend carries the role <see cref="Legend"/> once it has had views: that outlives the
/// assembly, which Revit deletes together with its last member.
/// </summary>
public static class AssemblyIdentity
{
    public const string Assembly = "Assembly";
    public const string Section = "Section";
    public const string Iso = "Iso";
    public const string Legend = "Legend";

    private static readonly Guid SchemaId = new("b3a0d6c4-5e2f-4a1b-9c7d-8e41f0a2d913");
    private static readonly Guid NameSchemaId = new("e6f1c0a8-7b24-4d59-b3a1-5c9d20f47e66");
    private const string NameField = "Name";
    private const string GroupKeyField = "GroupKey";
    private const string OwnerField = "OwnerUid";
    private const string RoleField = "Role";

    /// <summary>Needs an open transaction.</summary>
    public static void Write(Element element, string groupKey, string role)
    {
        var entity = new Entity(Schema());
        entity.Set(GroupKeyField, groupKey);
        entity.Set(OwnerField, element.UniqueId);
        entity.Set(RoleField, role);
        element.SetEntity(entity);
    }

    /// <summary>The group the element was last marked for; null when the add-in gave it no mark.</summary>
    public static string? GroupKey(Element element) =>
        Role(element) is null ? null : element.GetEntity(Schema()).Get<string>(GroupKeyField);

    /// <summary>
    /// Remembers the name the add-in gave (a view, or the type of this assembly), so that a name of the user's is told
    /// apart. Needs an open transaction.
    /// </summary>
    public static void WriteName(Element element, string name)
    {
        var entity = new Entity(NameSchema());
        entity.Set(NameField, name);
        element.SetEntity(entity);
    }

    public static string? GivenName(Element element)
    {
        var entity = element.GetEntity(NameSchema());
        return entity.IsValid() ? entity.Get<string>(NameField) : null;
    }

    private static Schema NameSchema()
    {
        if (Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(NameSchemaId) is { } existing) return existing;
        var builder = new SchemaBuilder(NameSchemaId);
        builder.SetSchemaName("DidDwcScheduleAssemblyName");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        builder.AddSimpleField(NameField, typeof(string));
        return builder.Finish();
    }

    /// <summary>The role the add-in gave this very element; null when it gave none.</summary>
    public static string? Role(Element element)
    {
        if (Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(SchemaId) is not { } schema) return null;
        var entity = element.GetEntity(schema);
        return entity.IsValid() && entity.Get<string>(OwnerField) == element.UniqueId
            ? entity.Get<string>(RoleField)
            : null;
    }

    private static Schema Schema()
    {
        if (Autodesk.Revit.DB.ExtensibleStorage.Schema.Lookup(SchemaId) is { } existing) return existing;
        var builder = new SchemaBuilder(SchemaId);
        builder.SetSchemaName("DidDwcScheduleAssembly");
        builder.SetReadAccessLevel(AccessLevel.Public);
        builder.SetWriteAccessLevel(AccessLevel.Public);
        builder.AddSimpleField(GroupKeyField, typeof(string));
        builder.AddSimpleField(OwnerField, typeof(string));
        builder.AddSimpleField(RoleField, typeof(string));
        return builder.Finish();
    }
}
