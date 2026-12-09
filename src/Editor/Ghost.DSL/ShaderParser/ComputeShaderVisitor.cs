using Antlr4.Runtime.Misc;
using Ghost.DSL.Grammar;
using Ghost.DSL.ShaderParser.Syntax;

namespace Ghost.DSL.ShaderParser;

internal class ComputeShaderVisitor : GhostComputeShaderParserBaseVisitor<object>
{
    public override object VisitComputeFile([NotNull] GhostComputeShaderParser.ComputeFileContext context)
    {
        return VisitCompute(context.compute(0));
    }

    private static string StripQuotes(string text)
    {
        if (text.Length >= 2 && text.StartsWith('"') && text.EndsWith('"'))
        {
            return text.Substring(1, text.Length - 2);
        }
        return text;
    }

    public override object VisitCompute([NotNull] GhostComputeShaderParser.ComputeContext context)
    {
        var compute = new ComputeShaderSyntax
        {
            Name = StripQuotes(context.STRING_LITERAL().GetText())
        };

        var computeBody = context.computeBody();
        if (computeBody != null)
        {
            var propertiesBlock = computeBody.propertiesBlock().FirstOrDefault();
            if (propertiesBlock != null)
            {
                compute.Properties = (PropertiesBlockSyntax)VisitPropertiesBlock(propertiesBlock);
            }

            foreach (var definesBlock in computeBody.definesBlock())
            {
                compute.Defines = (DefinesBlockSyntax)VisitDefinesBlock(definesBlock);
            }

            foreach (var includesBlock in computeBody.includesBlock())
            {
                compute.Includes = (IncludesBlockSyntax)VisitIncludesBlock(includesBlock);
            }

            var hlslBlock = computeBody.hlslBlock().FirstOrDefault();
            if (hlslBlock != null)
            {
                compute.Hlsl = (HlslBlockSyntax)VisitHlslBlock(hlslBlock);
            }

            foreach (var computeEntry in computeBody.computeEntry())
            {
                compute.ShaderEntries.Add((ShaderEntrySyntax)VisitComputeEntry(computeEntry));
            }

            foreach (var kwBlock in computeBody.keywordsBlock())
            {
                compute.Keywords = (KeywordsBlockSyntax)VisitKeywordsBlock(kwBlock);
            }
        }

        return compute;
    }

    public override object VisitKeywordsBlock([NotNull] GhostComputeShaderParser.KeywordsBlockContext context)
    {
        var keywords = new KeywordsBlockSyntax();

        foreach (var statement in context.keywordStatement())
        {
            var group = (KeywordGroupSyntax)VisitKeywordStatement(statement);
            keywords.Groups.Add(group);
        }

        return keywords;
    }

    public override object VisitKeywordStatement([NotNull] GhostComputeShaderParser.KeywordStatementContext context)
    {
        var group = new KeywordGroupSyntax();

        foreach (var item in context.keywordItem())
        {
            group.Keywords.Add(item.IDENTIFIER().GetText());
        }

        if (context.groupName != null)
        {
            group.Name = context.groupName.Text;
            group.HasExplicitGroupName = true;
        }
        else if (group.Keywords.Count > 0)
        {
            group.Name = group.Keywords[0];
        }

        return group;
    }

    public override object VisitDefinesBlock([NotNull] GhostComputeShaderParser.DefinesBlockContext context)
    {
        var defines = new DefinesBlockSyntax();

        foreach (var defineStmt in context.defineStatement())
        {
            defines.Defines.Add(defineStmt.IDENTIFIER().GetText());
        }

        return defines;
    }

    public override object VisitIncludesBlock([NotNull] GhostComputeShaderParser.IncludesBlockContext context)
    {
        var includes = new IncludesBlockSyntax();

        foreach (var includeStmt in context.includeStatement())
        {
            includes.Includes.Add(StripQuotes(includeStmt.STRING_LITERAL().GetText()));
        }

        return includes;
    }

    public override object VisitHlslBlock([NotNull] GhostComputeShaderParser.HlslBlockContext context)
    {
        var hlsl = new HlslBlockSyntax();

        // Get the text between the braces
        var start = context.LBRACE().Symbol.StopIndex + 1;
        var stop = context.RBRACE().Symbol.StartIndex - 1;

        if (stop >= start)
        {
            var input = context.Start.InputStream;
            hlsl.Code = input.GetText(new Interval(start, stop));
        }

        return hlsl;
    }

    public override object VisitComputeEntry([NotNull] GhostComputeShaderParser.ComputeEntryContext context)
    {
        var entry = new ShaderEntrySyntax
        {
            EntryType = context.IDENTIFIER().GetText(),
            ShaderPath = StripQuotes(context.STRING_LITERAL(0).GetText()),
            EntryPoint = StripQuotes(context.STRING_LITERAL(1).GetText())
        };

        return entry;
    }

    public override object VisitPropertiesBlock([NotNull] GhostComputeShaderParser.PropertiesBlockContext context)
    {
        var properties = new PropertiesBlockSyntax();

        foreach (var stmt in context.propertyStatement())
        {
            var prop = new PropertyStatementSyntax
            {
                Type = stmt.IDENTIFIER(0).GetText(),
                Name = stmt.IDENTIFIER(1).GetText(),
                DefaultValue = stmt.propertyDefaultValue()?.GetText()
            };

            foreach (var attrBlock in stmt.propertyAttributeBlock())
            {
                foreach (var attr in attrBlock.propertyAttribute())
                {
                    var attrSyntax = new PropertyAttributeSyntax
                    {
                        Name = attr.IDENTIFIER().GetText()
                    };
                    var args = attr.propertyAttributeArguments();
                    if (args != null)
                    {
                        foreach (var arg in args.propertyAttributeArgument())
                        {
                            attrSyntax.Arguments.Add(arg.GetText());
                        }
                    }

                    prop.Attributes.Add(attrSyntax);
                }
            }

            properties.Properties.Add(prop);
        }

        return properties;
    }
}
