using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.OpenApi;

namespace Geni;

internal class Generator(OpenApiDocument document)
{
    public CompilationUnitSyntax Generate()
    {
        var compilationUnitSyntax = SyntaxFactory.CompilationUnit();

        var inheritanceMap = BuildInheritanceMap(document.Components?.Schemas);

        var schemaGenerator = new OpenApiSchemaGenerator(inheritanceMap);

        foreach (var (name, schema) in document.Components?.Schemas ?? new Dictionary<string, IOpenApiSchema>())
        {
            compilationUnitSyntax =
                schemaGenerator.Generate(compilationUnitSyntax, name, schema, out _);
        }

        return compilationUnitSyntax;
    }

    private static Dictionary<string, string> BuildInheritanceMap(
        IDictionary<string, IOpenApiSchema>? schemas)
    {
        var map = new Dictionary<string, string>();
        foreach (var (parentName, schema) in schemas ?? new Dictionary<string, IOpenApiSchema>())
        {
            foreach (var oneOfSchema in schema.OneOf ?? [])
            {
                if (oneOfSchema is OpenApiSchemaReference { Reference.Id: { } childName })
                {
                    // NOTE: if a schema appears in multiple oneOf lists                                                                                                                                                  ┃
                    // that's a conflict — C# only supports single inheritance.                                                                                                                                           ┃
                    map[childName] = OpenApiSchemaGenerator.CreateClassNameNormalized(parentName);
                }
            }
        }

        return map;
    }
}

internal class GeneratedType
{
    public required TypeSyntax Type { get; init; }
    public required bool IsReferenceType { get; init; }
    public required bool AllowsNull { get; init; }
}

internal class OpenApiSchemaGenerator(Dictionary<string, string> inheritanceMap)
{
    private enum GenerationState
    {
        InProgress,
        Complete
    }

    private readonly Dictionary<string, GenerationState> _states = [];
    private readonly Dictionary<string, GeneratedType> _knownTypes = [];

    public CompilationUnitSyntax Generate(
        CompilationUnitSyntax compilationUnitSyntax,
        string schemaName,
        IOpenApiSchema schema,
        out GeneratedType generatedType)
    {
        var schemaType = schema.Type;

        if (schemaType is null or JsonSchemaType.Null)
        {
            generatedType = new()
            {
                Type = SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.ObjectKeyword)),
                IsReferenceType = true,
                AllowsNull = true,
            };

            return compilationUnitSyntax;
        }

        var allowsNull = AllowsNull(schemaType);
        var nonNullType = WithoutNull(schemaType.Value);

        if (!IsSingleType(nonNullType))
        {
            generatedType = new()
            {
                Type = SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.ObjectKeyword)),
                IsReferenceType = true,
                AllowsNull = allowsNull,
            };

            return compilationUnitSyntax;
        }

        switch (nonNullType)
        {
            case JsonSchemaType.Boolean:
                generatedType = new()
                {
                    Type = SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.BoolKeyword)),
                    IsReferenceType = false,
                    AllowsNull = allowsNull,
                };

                return compilationUnitSyntax;
            case JsonSchemaType.Integer:
                generatedType = new()
                {
                    Type = SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.IntKeyword)),
                    IsReferenceType = false,
                    AllowsNull = allowsNull,
                };

                return compilationUnitSyntax;
            case JsonSchemaType.Number:
                generatedType = new()
                {
                    Type = SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.DoubleKeyword)),
                    IsReferenceType = false,
                    AllowsNull = allowsNull,
                };

                return compilationUnitSyntax;
            case JsonSchemaType.String:
                generatedType = new()
                {
                    Type = SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.StringKeyword)),
                    IsReferenceType = true,
                    AllowsNull = allowsNull,
                };

                return compilationUnitSyntax;
            case JsonSchemaType.Null:
                throw new InvalidOperationException("Unreachable.");
            case JsonSchemaType.Object:
                if (schemaName is null)
                {
                    throw new NotImplementedException();
                }

                if (_knownTypes.TryGetValue(schemaName, out var knownType))
                {
                    generatedType = knownType;
                    return compilationUnitSyntax;
                }

                var className = CreateClassNameNormalized(schemaName);
                generatedType = new()
                {
                    Type = SyntaxFactory.IdentifierName(className),
                    IsReferenceType = true,
                    AllowsNull = allowsNull,
                };

                _knownTypes[schemaName] = generatedType;
                _states[schemaName] = GenerationState.InProgress;

                var classDecl =
                    SyntaxFactory
                        .ClassDeclaration(className)
                        .AddModifiers(SyntaxFactory.Token(SyntaxKind.PublicKeyword));

                if (inheritanceMap.TryGetValue(schemaName, out var baseClassName))
                {
                    BaseTypeSyntax baseType = SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName(baseClassName));
                    classDecl = classDecl.WithBaseList(SyntaxFactory.BaseList([baseType]));
                }

                foreach (var oneOfSchema in schema.OneOf ?? [])
                {
                    GeneratedType innerOneOfGeneratedType;

                    var effectiveInnerSchema = oneOfSchema;

                    if (effectiveInnerSchema is OpenApiSchemaReference reference)
                    {
                        effectiveInnerSchema = reference.Target ?? oneOfSchema;

                        compilationUnitSyntax = Generate(
                            compilationUnitSyntax,
                            reference.Reference.Id ?? throw new NotImplementedException(),
                            effectiveInnerSchema,
                            out innerOneOfGeneratedType);
                    }
                    else
                    {
                        throw new NotImplementedException();
                    }

                    var attributeName =
                        SyntaxFactory.ParseName("System.Text.Json.Serialization.JsonDerivedTypeAttribute");
                    var firstArg =
                        SyntaxFactory.AttributeArgument(SyntaxFactory.TypeOfExpression(innerOneOfGeneratedType.Type));
                    var secondArg = SyntaxFactory
                        .AttributeArgument(SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression,
                            SyntaxFactory.Literal(innerOneOfGeneratedType.Type.ToString())))
                        .WithNameColon(SyntaxFactory.NameColon(SyntaxFactory.IdentifierName("typeDiscriminator")));
                    var argumentList =
                        SyntaxFactory.AttributeArgumentList(
                            SyntaxFactory.SeparatedList<AttributeArgumentSyntax>([firstArg, secondArg]));
                    var jsonDerivedTypeAttribute = SyntaxFactory.Attribute(attributeName, argumentList);

                    var attributeList =
                        SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(jsonDerivedTypeAttribute));
                    classDecl = classDecl.AddAttributeLists(attributeList);
                }

                foreach (var (propertyName, innerSchema) in schema.Properties ??
                                                            new Dictionary<string, IOpenApiSchema>())
                {
                    GeneratedType innerGeneratedType;

                    var effectiveInnerSchema = innerSchema;

                    if (effectiveInnerSchema is OpenApiSchemaReference reference)
                    {
                        effectiveInnerSchema = reference.Target ?? innerSchema;

                        compilationUnitSyntax = Generate(
                            compilationUnitSyntax,
                            reference.Reference.Id ?? throw new NotImplementedException(),
                            effectiveInnerSchema,
                            out innerGeneratedType);
                    }
                    else
                    {
                        compilationUnitSyntax = Generate(
                            compilationUnitSyntax,
                            $"{schemaName}_{propertyName}",
                            effectiveInnerSchema,
                            out innerGeneratedType);
                    }

                    var isRequired = schema.Required?.Contains(propertyName) == true;

                    var propertyAllowsNull = innerGeneratedType.AllowsNull || !isRequired;

                    var propertyType = ApplyNullability(
                        innerGeneratedType,
                        propertyAllowsNull);

                    SyntaxToken[] modifiers = isRequired
                        ?
                        [
                            SyntaxFactory.Token(SyntaxKind.PublicKeyword),
                            SyntaxFactory.Token(SyntaxKind.RequiredKeyword),
                        ]
                        :
                        [
                            SyntaxFactory.Token(SyntaxKind.PublicKeyword),
                        ];

                    var attributes = new List<AttributeListSyntax>();

                    var jsonPropNameAttribute = SyntaxFactory.Attribute(
                            SyntaxFactory.ParseName("System.Text.Json.Serialization.JsonPropertyNameAttribute"))
                        .WithArgumentList(
                            SyntaxFactory.AttributeArgumentList(
                                SyntaxFactory.SingletonSeparatedList(
                                    SyntaxFactory.AttributeArgument(
                                        SyntaxFactory.LiteralExpression(
                                            SyntaxKind.StringLiteralExpression,
                                            SyntaxFactory.Literal(propertyName))))));
                    var attributeList =
                        SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(jsonPropNameAttribute));
                    attributes.Add(attributeList);

                    if (effectiveInnerSchema.MinLength is { } minLength)
                    {

                        var minLenAttribute = SyntaxFactory.Attribute(
                                SyntaxFactory.ParseName("System.ComponentModel.DataAnnotations.MinLengthAttribute"))
                            .WithArgumentList(
                                SyntaxFactory.AttributeArgumentList(
                                    SyntaxFactory.SingletonSeparatedList(
                                        SyntaxFactory.AttributeArgument(
                                            SyntaxFactory.LiteralExpression(
                                                SyntaxKind.NumericLiteralExpression,
                                                SyntaxFactory.Literal(minLength))))));
                        var minLenAttributeList =
                            SyntaxFactory.AttributeList(SyntaxFactory.SingletonSeparatedList(minLenAttribute));
                        attributes.Add(minLenAttributeList);
                    }

                    var name = CreatePropertyNameNormalized(propertyName);
                    var property =
                        SyntaxFactory.PropertyDeclaration(
                                propertyType,
                                name)
                            .AddAttributeLists(attributes.ToArray())
                            .AddModifiers(modifiers)
                            .AddAccessorListAccessors(
                                SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
                                    .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)),
                                SyntaxFactory.AccessorDeclaration(SyntaxKind.InitAccessorDeclaration)
                                    .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)));

                    classDecl = classDecl.AddMembers(property);
                }

                _states[schemaName] = GenerationState.Complete;

                return compilationUnitSyntax.AddMembers(classDecl);
            case JsonSchemaType.Array:
                throw new NotImplementedException();
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    internal static string CreateClassNameNormalized(string schemaName)
    {
        if (string.IsNullOrWhiteSpace(schemaName))
        {
            throw new ArgumentException("Schema name cannot be empty.", nameof(schemaName));
        }

        var parts = schemaName
            .Split(['-', '_', ' '], StringSplitOptions.RemoveEmptyEntries);

        var name = string.Join('_', parts.Select(static part => char.ToUpperInvariant(part[0]) + part[1..]));

        if (char.IsDigit(name[0]))
        {
            name = "_" + name;
        }

        if (SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None)
        {
            name = "@" + name;
        }

        return name;
    }

    private static string CreatePropertyNameNormalized(string propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
        {
            throw new ArgumentException("Property name cannot be empty.", nameof(propertyName));
        }

        var parts = propertyName
            .Split(['-', '_', ' '], StringSplitOptions.RemoveEmptyEntries);

        var name = string.Concat(parts.Select(static part => char.ToUpperInvariant(part[0]) + part[1..]));

        if (char.IsDigit(name[0]))
        {
            name = "_" + name;
        }

        if (SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None)
        {
            name = "@" + name;
        }

        return name;
    }

    private static JsonSchemaType WithoutNull(JsonSchemaType type)
    {
        return type & ~JsonSchemaType.Null;
    }

    private static bool AllowsNull(JsonSchemaType? type)
    {
        return type.HasValue && type.Value.HasFlag(JsonSchemaType.Null);
    }

    private static bool IsSingleType(JsonSchemaType type)
    {
        return type is
            JsonSchemaType.Boolean or
            JsonSchemaType.Integer or
            JsonSchemaType.Number or
            JsonSchemaType.String or
            JsonSchemaType.Object or
            JsonSchemaType.Array;
    }

    private static TypeSyntax ApplyNullability(
        GeneratedType generatedType,
        bool isNullable)
    {
        return !isNullable
            ? generatedType.Type
            : SyntaxFactory.NullableType(generatedType.Type);
    }
}
