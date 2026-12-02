using DotGram;

namespace Calculator;

[Gram("""
	trivia = Std.Spacing?

	Value : @int = d: Std.Digits => @(int.Parse(d))

	Expr : Value = left: Expr & '+' & right: Expr  << 1 => @(left + right)
	             | left: Expr & '*' & right: Expr  << 2 => @(left * right)
	             | '(' & inner: Expr & ')'              => @(inner)
	             | value: Value                         => @(value)

	Whole : Value = { e: Expr } => @(e)

	parse Whole as Evaluate
	""")]
public static partial class Grammar;
