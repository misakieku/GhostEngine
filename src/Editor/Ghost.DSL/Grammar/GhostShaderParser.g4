parser grammar GhostShaderParser;

options {
    tokenVocab = GhostShaderLexer;
}

// Top-level rule
shaderFile: shader + EOF;

shader:
    SHADER STRING_LITERAL (COLON STRING_LITERAL)? LBRACE
        shaderBody
    RBRACE;

shaderBody:
    (propertiesBlock | includesBlock | pipelineBlock | hlslBlock | strategyBlock | passBlock | keywordsBlock | functionCall)*;

// Properties block
propertiesBlock:
    PROPERTIES LBRACE
        propertyStatement*
    RBRACE;

propertyAttributeBlock:
    LBRACK propertyAttribute (COMMA propertyAttribute)* RBRACK;

propertyAttribute:
    IDENTIFIER (LPAREN propertyAttributeArguments? RPAREN)?;

propertyAttributeArguments:
    propertyAttributeArgument (COMMA propertyAttributeArgument)*;

propertyAttributeArgument:
    MINUS? NUMBER | STRING_LITERAL | IDENTIFIER;

propertyStatement:
    propertyAttributeBlock* IDENTIFIER IDENTIFIER (EQUALS propertyDefaultValue)? SEMICOLON;

propertyDefaultValue:
    IDENTIFIER LPAREN propertyDefaultArguments? RPAREN
    | MINUS? NUMBER
    | STRING_LITERAL
    | IDENTIFIER;

propertyDefaultArguments:
    propertyDefaultArgument (COMMA propertyDefaultArgument)*;

propertyDefaultArgument:
    MINUS? NUMBER | IDENTIFIER | STRING_LITERAL;

// Pipeline block
pipelineBlock:
    PIPELINE LBRACE
        pipelineStatement*
    RBRACE;

pipelineStatement:
    IDENTIFIER EQUALS IDENTIFIER SEMICOLON;

// Pass block
passBlock:
    PASS STRING_LITERAL LBRACE
        passBody
    RBRACE;

// Template
passBody:
    (definesBlock | includesBlock | pipelineBlock | hlslBlock | keywordsBlock | shaderEntry)*;

keywordsBlock:
    KEYWORDS LBRACE
        keywordStatement*
    RBRACE;

keywordStatement:
    (groupName=IDENTIFIER COLON)? keywordItem (COMMA keywordItem)* SEMICOLON;

keywordItem:
    IDENTIFIER;

definesBlock:
    DEFINES LBRACE
        defineStatement*
    RBRACE;

defineStatement:
    IDENTIFIER SEMICOLON;

includesBlock:
    INCLUDES LBRACE
        includeStatement*
    RBRACE;

includeStatement:
    STRING_LITERAL SEMICOLON;
hlslBlock:
    HLSL LBRACE
        hlslBody
    RBRACE;

// Recursively matches content, ensuring braces are balanced.
hlslBody:
    (
        ~(LBRACE | RBRACE)   // Match ANY token except open/close braces
        | 
        LBRACE hlslBody RBRACE  // Or match a nested block recursively
    )*;

strategyBlock:
    STRATEGY slot=(STRING_LITERAL | IDENTIFIER) (typeName=(STRING_LITERAL | IDENTIFIER))? (LPAREN filePath=STRING_LITERAL RPAREN SEMICOLON | LBRACE hlslBody RBRACE);

shaderEntry:
    IDENTIFIER STRING_LITERAL COLON STRING_LITERAL SEMICOLON;

functionCall:
    IDENTIFIER LPAREN functionArguments? RPAREN SEMICOLON;

functionArguments:
    functionArgument (COMMA functionArgument)*;

functionArgument:
    STRING_LITERAL | NUMBER | IDENTIFIER;
