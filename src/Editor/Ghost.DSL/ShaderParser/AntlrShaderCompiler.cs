using Antlr4.Runtime;
using Ghost.Core.Graphics;
using Ghost.DSL.Grammar;
using Ghost.DSL.ShaderCompiler;
using Ghost.DSL.ShaderParser.Syntax;

namespace Ghost.DSL.ShaderParser;

public class AntlrShaderCompiler
{
    public static GraphicsShaderSyntax? ParseShaders(string source, List<DSLShaderError> errors)
    {
        try
        {
            var inputStream = new AntlrInputStream(source);
            var lexer = new GhostShaderLexer(inputStream);

            // Capture lexer errors
            lexer.RemoveErrorListeners();
            var lexerErrorListener = new ErrorListener(errors);
            lexer.AddErrorListener(lexerErrorListener);

            var tokenStream = new CommonTokenStream(lexer);
            var parser = new GhostShaderParser(tokenStream);

            // Capture parser errors
            parser.RemoveErrorListeners();
            var parserErrorListener = new ErrorListener(errors);
            parser.AddErrorListener(parserErrorListener);

            var tree = parser.shaderFile();

            if (errors.Count > 0)
            {
                return null;
            }

            var visitor = new ShaderVisitor();
            return (GraphicsShaderSyntax)visitor.Visit(tree);
        }
        catch (Exception ex)
        {
            errors.Add(new DSLShaderError
            {
                message = $"Unexpected error during parsing: {ex.Message}",
                line = -1,
                column = -1
            });

            return null;
        }
    }

    public static ComputeShaderSyntax? ParseComputeShaders(string source, List<DSLShaderError> errors)
    {
        errors.Clear();

        try
        {
            var inputStream = new AntlrInputStream(source);
            var lexer = new GhostShaderLexer(inputStream);

            // Capture lexer errors
            lexer.RemoveErrorListeners();
            var lexerErrorListener = new ErrorListener(errors);
            lexer.AddErrorListener(lexerErrorListener);

            var tokenStream = new CommonTokenStream(lexer);
            var parser = new GhostComputeShaderParser(tokenStream);

            // Capture parser errors
            parser.RemoveErrorListeners();
            var parserErrorListener = new ErrorListener(errors);
            parser.AddErrorListener(parserErrorListener);

            var tree = parser.computeFile();

            if (errors.Count > 0)
            {
                return null;
            }

            var visitor = new ComputeShaderVisitor();
            return (ComputeShaderSyntax)visitor.Visit(tree);
        }
        catch (Exception ex)
        {
            errors.Add(new DSLShaderError
            {
                message = $"Unexpected error during parsing: {ex.Message}",
                line = -1,
                column = -1
            });
            return null;
        }
    }

    public static ComputeShaderSemantics? ConvertToComputeSemantics(ComputeShaderSyntax syntax, out List<DSLShaderError> errors)
    {
        errors = new List<DSLShaderError>();

        if (string.IsNullOrWhiteSpace(syntax.Name))
        {
            errors.Add(new DSLShaderError
            {
                message = "Compute shader name cannot be empty.",
                line = 0,
                column = 0
            });
            return null;
        }

        var semantics = new ComputeShaderSemantics
        {
            name = syntax.Name,
            defines = syntax.Defines?.Defines ?? new List<string>(),
            includes = syntax.Includes?.Includes ?? new List<string>(),
            hlsl = syntax.Hlsl?.Code
        };

        ConvertKeywords(syntax.Keywords, semantics.keywordGroups);

        if (syntax.Properties != null)
        {
            ConvertProperties(syntax.Properties, semantics.properties);
        }


        foreach (var entry in syntax.ShaderEntries)
        {
            var entryType = entry.EntryType.ToLower();
            if (entryType == "cs")
            {
                semantics.entryPoints ??= new List<ShaderEntryPoint>();
                semantics.entryPoints.Add(new ShaderEntryPoint
                {
                    shaderPath = entry.ShaderPath,
                    entry = entry.EntryPoint
                });
            }
            else
            {
                errors.Add(new DSLShaderError
                {
                    message = $"Unknown compute shader entry type '{entry.EntryType}'. Expected 'compute' or 'cs'.",
                    line = 0,
                    column = 0
                });
            }
        }

        if (semantics.entryPoints == null)
        {
            errors.Add(new DSLShaderError
            {
                message = $"Compute shader '{syntax.Name}' must contain a compute/cs entry declaration.",
                line = 0,
                column = 0
            });
        }

        if (semantics.entryPoints != null && semantics.entryPoints.Count > 8)
        {
            errors.Add(new DSLShaderError
            {
                message = $"Compute shader '{syntax.Name}' cannot have more than 8 entry points.",
                line = 0,
                column = 0
            });
        }

        return semantics;
    }

    private static PipelineSemantic? ConvertPipeline(PipelineBlockSyntax? pipeline, List<DSLShaderError> errors)
    {
        if (pipeline == null || pipeline.Statements.Count == 0)
        {
            return null;
        }

        var semantic = new PipelineSemantic();

        foreach (var (key, value) in pipeline.Statements)
        {
            switch (key.ToLower())
            {
                case "ztest":
                    semantic.zTest = value.ToLower() switch
                    {
                        "disabled" => ZTest.Disabled,
                        "less" => ZTest.Less,
                        "less_equal" => ZTest.LessEqual,
                        "equal" => ZTest.Equal,
                        "greater_equal" => ZTest.GreaterEqual,
                        "greater" => ZTest.Greater,
                        "not_equal" => ZTest.NotEqual,
                        "always" => ZTest.Always,
                        _ => ZTest.Disabled
                    };
                    break;
                case "zwrite":
                    semantic.zWrite = value.ToLower() == "on" ? ZWrite.On : ZWrite.Off;
                    break;
                case "cull":
                    semantic.cull = value.ToLower() switch
                    {
                        "off" => Cull.Off,
                        "front" => Cull.Front,
                        "back" => Cull.Back,
                        _ => Cull.Off
                    };
                    break;
                case "blend":
                    semantic.blend = value.ToLower() switch
                    {
                        "opaque" => Blend.Opaque,
                        "alpha" => Blend.Alpha,
                        "additive" => Blend.Additive,
                        "multiply" => Blend.Multiply,
                        "premultiplied_alpha" => Blend.PremultipliedAlpha,
                        "pure_additive" => Blend.PureAdditive,
                        _ => Blend.Opaque
                    };
                    break;
                case "color_mask":
                    if (value.Equals("all", StringComparison.CurrentCultureIgnoreCase))
                    {
                        semantic.colorMask = ColorWriteMask.All;
                    }
                    else if (value.Equals("none", StringComparison.CurrentCultureIgnoreCase))
                    {
                        semantic.colorMask = ColorWriteMask.None;
                    }
                    else
                    {
                        ColorWriteMask mask = 0;
                        foreach (var c in value.ToLower())
                        {
                            switch (c)
                            {
                                case 'r':
                                    mask |= ColorWriteMask.Red;
                                    break;
                                case 'g':
                                    mask |= ColorWriteMask.Green;
                                    break;
                                case 'b':
                                    mask |= ColorWriteMask.Blue;
                                    break;
                                case 'a':
                                    mask |= ColorWriteMask.Alpha;
                                    break;
                                default:
                                    errors.Add(new DSLShaderError
                                    {
                                        message = $"Unknown color mask character '{c}' in '{value}'.",
                                        line = 0,
                                        column = 0
                                    });
                                    break;
                            }
                        }
                        semantic.colorMask = mask;
                    }

                    break;
            }
        }

        return semantic;
    }

    private static ShaderPassSemantic? ConvertPass(PassBlockSyntax pass, List<DSLShaderError> errors)
    {
        var semantic = new ShaderPassSemantic
        {
            name = pass.Name,
            hlsl = pass.Hlsl?.Code,
            defines = pass.Defines?.Defines,
            includes = pass.Includes?.Includes,
            localPipeline = ConvertPipeline(pass.LocalPipeline, errors)
        };

        ConvertKeywords(pass.Keywords, semantic.keywordGroups);


        foreach (var entry in pass.ShaderEntries)
        {
            var entryType = entry.EntryType.ToLower();
            var shaderEntry = new ShaderEntryPoint
            {
                shaderPath = entry.ShaderPath,
                entry = entry.EntryPoint
            };

            switch (entryType)
            {
                case "ms":
                    semantic.meshShader = shaderEntry;
                    break;
                case "ps":
                    semantic.pixelShader = shaderEntry;
                    break;
                case "as":
                    semantic.amplificationShader = shaderEntry;
                    break;
                default:
                    errors.Add(new DSLShaderError
                    {
                        message = $"Unknown shader entry type '{entry.EntryType}'.",
                        line = 0,
                        column = 0
                    });
                    break;
            }
        }

        if (semantic.meshShader.shaderPath == null)
        {
            errors.Add(new DSLShaderError
            {
                message = $"Pass '{pass.Name}' must contain a mesh/ms shader declaration.",
                line = 0,
                column = 0
            });
        }

        return semantic;
    }

    public static GraphicsShaderSemantics? ConvertToSemantics(GraphicsShaderSyntax syntax, out List<DSLShaderError> errors)
    {
        errors = new List<DSLShaderError>();

        if (string.IsNullOrWhiteSpace(syntax.Name))
        {
            errors.Add(new DSLShaderError
            {
                message = "Shader name cannot be empty.",
                line = 0,
                column = 0
            });
            return null;
        }

        var semantics = new GraphicsShaderSemantics
        {
            name = syntax.Name,
            templateName = syntax.TemplateName,
            hlsl = syntax.Hlsl?.Code,
            includes = syntax.Includes?.Includes ?? new List<string>(),
            pipeline = ConvertPipeline(syntax.Pipeline, errors)
        };

        ConvertKeywords(syntax.Keywords, semantics.keywordGroups);

        if (syntax.Properties != null)
        {
            ConvertProperties(syntax.Properties, semantics.properties);
        }

        if (string.IsNullOrEmpty(syntax.TemplateName) && syntax.Passes.Count == 0)
        {
            errors.Add(new DSLShaderError
            {
                message = "Shader must either inherit from a template (e.g. : \"Lit\") or contain pass definitions.",
                line = 0,
                column = 0
            });
        }

        foreach (var strat in syntax.Strategies)
        {
            if (string.IsNullOrWhiteSpace(strat.SlotName))
            {
                errors.Add(new DSLShaderError
                {
                    message = "Strategy slot name cannot be empty.",
                    line = 0,
                    column = 0
                });
                continue;
            }

            var typeName = strat.TypeName ?? strat.SlotName;
            semantics.strategies[strat.SlotName] = new StrategySemantic
            {
                slotName = strat.SlotName,
                typeName = typeName,
                filePath = strat.FilePath,
                hlsl = strat.Code
            };
        }

        foreach (var pass in syntax.Passes)
        {
            var passSemantic = ConvertPass(pass, errors);
            if (passSemantic != null)
            {
                semantics.passes.Add(passSemantic);
            }
        }

        return semantics;
    }

    private static void ConvertKeywords(KeywordsBlockSyntax? keywords, List<IKeywordDef> dst)
    {
        if (keywords == null)
        {
            return;
        }

        foreach (var group in keywords.Groups)
        {
            if (group.Keywords.Count == 0)
            {
                continue;
            }

            if (!group.HasExplicitGroupName && group.Keywords.Count == 1)
            {
                dst.Add(new KeywordDef
                {
                    Name = group.Keywords[0],
                    Keyword = group.Keywords[0],
                });
            }
            else
            {
                dst.Add(new KeywordGroupDef
                {
                    Name = string.IsNullOrEmpty(group.Name) ? group.Keywords[0] : group.Name,
                    Keywords = group.Keywords.ToArray(),
                });
            }
        }
    }

    private static void ConvertProperties(PropertiesBlockSyntax? syntax, List<PropertySemantic> dst)
    {
        if (syntax == null)
        {
            return;
        }

        foreach (var prop in syntax.Properties)
        {
            var semantic = new PropertySemantic
            {
                type = prop.Type,
                name = prop.Name,
                defaultValue = prop.DefaultValue
            };

            foreach (var attr in prop.Attributes)
            {
                semantic.attributes.Add(new PropertyAttributeSemantic
                {
                    name = attr.Name,
                    arguments = new List<string>(attr.Arguments)
                });
            }

            dst.Add(semantic);
        }
    }

    private class ErrorListener : BaseErrorListener, IAntlrErrorListener<int>, IAntlrErrorListener<IToken>
    {
        private readonly List<DSLShaderError> _errors;

        public ErrorListener(List<DSLShaderError> errors)
        {
            _errors = errors;
        }

        public void SyntaxError(TextWriter output, IRecognizer recognizer, int offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e)
        {
            _errors.Add(new DSLShaderError
            {
                message = msg,
                line = line,
                column = charPositionInLine
            });
        }

        public new void SyntaxError(TextWriter output, IRecognizer recognizer, IToken offendingSymbol, int line, int charPositionInLine, string msg, RecognitionException e)
        {
            _errors.Add(new DSLShaderError
            {
                message = msg,
                line = line,
                column = charPositionInLine
            });
        }
    }
}
