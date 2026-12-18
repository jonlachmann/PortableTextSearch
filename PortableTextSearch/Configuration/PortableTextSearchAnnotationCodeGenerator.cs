using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace PortableTextSearch.Configuration;

internal sealed class PortableTextSearchAnnotationCodeGenerator(AnnotationCodeGeneratorDependencies dependencies)
    : AnnotationCodeGenerator(dependencies)
{
    public override IReadOnlyList<MethodCallCodeFragment> GenerateFluentApiCalls(
        IEntityType entityType,
        IDictionary<string, IAnnotation> annotations)
    {
        var fragments = new List<MethodCallCodeFragment>(base.GenerateFluentApiCalls(entityType, annotations));

        foreach (var name in new[] { TextSearchAnnotationNames.SearchableProperties, TextSearchAnnotationNames.SqliteTokenizer })
        {
            if (!annotations.Remove(name, out var annotation))
            {
                continue;
            }

            if (annotation.Value is string value && !string.IsNullOrWhiteSpace(value))
            {
                fragments.Add(new MethodCallCodeFragment("HasAnnotation", name, value));
            }
        }

        return fragments;
    }
}
