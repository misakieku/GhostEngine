using Antlr4.Runtime.Misc;
using Ghost.DSL.Grammar;
using Ghost.DSL.ShaderParser.Syntax;

namespace Ghost.DSL.ShaderParser;

public class ShaderVisitor : GhostShaderParserBaseVisitor<object>
{
    public override object VisitShaderFile([NotNull] GhostShaderParser.ShaderFileContext context)
    {
        return VisitShader(context.shader(0));
    }

    public override object VisitShader([NotNull] GhostShaderParser.ShaderContext context)
    {
        var shader = new GraphicsShaderSyntax
        {
            Name = StripQuotes(context.STRING_LITERAL(0).GetText())
        };

        if (context.STRING_LITERAL().Length > 1)
        {
            shader.TemplateName = StripQuotes(context.STRING_LITERAL(1).GetText());
        }

        var shaderBody = context.shaderBody();
        if (shaderBody != null)
        {
            var propertiesBlock = shaderBody.propertiesBlock().FirstOrDefault();
            if (propertiesBlock != null)
            {
                shader.Properties = (PropertiesBlockSyntax)VisitPropertiesBlock(propertiesBlock);
            }

            var includesBlock = shaderBody.includesBlock().FirstOrDefault();
            if (includesBlock != null)
            {
                shader.Includes = (IncludesBlockSyntax)VisitIncludesBlock(includesBlock);
            }

            var hlslBlock = shaderBody.hlslBlock().FirstOrDefault();
            if (hlslBlock != null)
            {
                shader.Hlsl = (HlslBlockSyntax)VisitHlslBlock(hlslBlock);
            }

            foreach (var pipelineBlock in shaderBody.pipelineBlock())
            {
                shader.Pipeline = (PipelineBlockSyntax)VisitPipelineBlock(pipelineBlock);
            }

            foreach (var passBlock in shaderBody.passBlock())
            {
                shader.Passes.Add((PassBlockSyntax)VisitPassBlock(passBlock));
            }

            foreach (var stratBlock in shaderBody.strategyBlock())
            {
                shader.Strategies.Add((StrategyBlockSyntax)VisitStrategyBlock(stratBlock));
            }

            foreach (var kwBlock in shaderBody.keywordsBlock())
            {
                shader.Keywords = (KeywordsBlockSyntax)VisitKeywordsBlock(kwBlock);
            }

            foreach (var funcCall in shaderBody.functionCall())
            {
                shader.FunctionCalls.Add((FunctionCallSyntax)VisitFunctionCall(funcCall));
            }
        }

        return shader;
    }

    public override object VisitPropertiesBlock([NotNull] GhostShaderParser.PropertiesBlockContext context)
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

    public override object VisitPipelineBlock([NotNull] GhostShaderParser.PipelineBlockContext context)
    {
        var pipeline = new PipelineBlockSyntax();

        foreach (var statement in context.pipelineStatement())
        {
            var key = statement.IDENTIFIER(0).GetText();
            var value = statement.IDENTIFIER(1).GetText();
            pipeline.Statements[key] = value;
        }

        return pipeline;
    }

    public override object VisitPassBlock([NotNull] GhostShaderParser.PassBlockContext context)
    {
        var pass = new PassBlockSyntax
        {
            Name = StripQuotes(context.STRING_LITERAL().GetText())
        };

        var passBody = context.passBody();
        if (passBody != null)
        {
            foreach (var definesBlock in passBody.definesBlock())
            {
                pass.Defines = (DefinesBlockSyntax)VisitDefinesBlock(definesBlock);
            }

            foreach (var includesBlock in passBody.includesBlock())
            {
                pass.Includes = (IncludesBlockSyntax)VisitIncludesBlock(includesBlock);
            }

            foreach (var pipelineBlock in passBody.pipelineBlock())
            {
                pass.LocalPipeline = (PipelineBlockSyntax)VisitPipelineBlock(pipelineBlock);
            }

            foreach (var hlslBlock in passBody.hlslBlock())
            {
                pass.Hlsl = (HlslBlockSyntax)VisitHlslBlock(hlslBlock);
            }

            foreach (var shaderEntry in passBody.shaderEntry())
            {
                pass.ShaderEntries.Add((ShaderEntrySyntax)VisitShaderEntry(shaderEntry));
            }

            foreach (var kwBlock in passBody.keywordsBlock())
            {
                pass.Keywords = (KeywordsBlockSyntax)VisitKeywordsBlock(kwBlock);
            }
        }

        return pass;
    }

    public override object VisitKeywordsBlock([NotNull] GhostShaderParser.KeywordsBlockContext context)
    {
        var keywords = new KeywordsBlockSyntax();

        foreach (var statement in context.keywordStatement())
        {
            var group = (KeywordGroupSyntax)VisitKeywordStatement(statement);
            keywords.Groups.Add(group);
        }

        return keywords;
    }

    public override object VisitKeywordStatement([NotNull] GhostShaderParser.KeywordStatementContext context)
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

    public override object VisitDefinesBlock([NotNull] GhostShaderParser.DefinesBlockContext context)
    {
        var defines = new DefinesBlockSyntax();

        foreach (var defineStmt in context.defineStatement())
        {
            defines.Defines.Add(defineStmt.IDENTIFIER().GetText());
        }

        return defines;
    }

    public override object VisitIncludesBlock([NotNull] GhostShaderParser.IncludesBlockContext context)
    {
        var includes = new IncludesBlockSyntax();

        foreach (var includeStmt in context.includeStatement())
        {
            includes.Includes.Add(StripQuotes(includeStmt.STRING_LITERAL().GetText()));
        }

        return includes;
    }

    public override object VisitHlslBlock([NotNull] GhostShaderParser.HlslBlockContext context)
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

    public override object VisitStrategyBlock([NotNull] GhostShaderParser.StrategyBlockContext context)
    {
        var syntax = new StrategyBlockSyntax
        {
            SlotName = StripQuotes(context.slot.Text)
        };

        if (context.typeName != null)
        {
            syntax.TypeName = StripQuotes(context.typeName.Text);
        }

        if (context.filePath != null)
        {
            syntax.FilePath = StripQuotes(context.filePath.Text);
        }
        else if (context.LBRACE() != null && context.RBRACE() != null)
        {
            var start = context.LBRACE().Symbol.StopIndex + 1;
            var stop = context.RBRACE().Symbol.StartIndex - 1;

            if (stop >= start)
            {
                var input = context.Start.InputStream;
                syntax.Code = input.GetText(new Interval(start, stop));
            }
            else
            {
                syntax.Code = string.Empty;
            }
        }

        return syntax;
    }

    public override object VisitShaderEntry([NotNull] GhostShaderParser.ShaderEntryContext context)
    {
        var entry = new ShaderEntrySyntax
        {
            EntryType = context.IDENTIFIER().GetText(),
            ShaderPath = StripQuotes(context.STRING_LITERAL(0).GetText()),
            EntryPoint = StripQuotes(context.STRING_LITERAL(1).GetText())
        };

        return entry;
    }

    public override object VisitFunctionCall([NotNull] GhostShaderParser.FunctionCallContext context)
    {
        var funcCall = new FunctionCallSyntax
        {
            Name = context.IDENTIFIER().GetText()
        };

        if (context.functionArguments() != null)
        {
            foreach (var arg in context.functionArguments().functionArgument())
            {
                var text = arg.GetText();
                if (text.StartsWith('"'))
                {
                    text = StripQuotes(text);
                }
                funcCall.Arguments.Add(text);
            }
        }

        return funcCall;
    }

    private static string StripQuotes(string text)
    {
        if (text.Length >= 2 && text.StartsWith('"') && text.EndsWith('"'))
        {
            return text.Substring(1, text.Length - 2);
        }
        return text;
    }
}
