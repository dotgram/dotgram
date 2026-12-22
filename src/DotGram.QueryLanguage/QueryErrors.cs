using System;

namespace DotGram.QueryLanguage;

/// <summary>What is wrong with a query text or with the values passed with it.</summary>
/// <remarks>
/// The names of the members are the <c>"code"</c> of <see cref="QueryError.ToJson"/>, and do not change. One more code is
/// kept for JSON alone: <c>Failed</c>, a failure of the provider after the rows started, which no
/// <see cref="QueryException"/> carries.
/// </remarks>
public enum QueryErrorCode
{
	/// <summary>The text is not the language.</summary>
	Syntax = 1,

	/// <summary>A name the model does not expose, or does not expose for the use it is put to.</summary>
	UnknownName = 2,

	/// <summary>Values the language does not combine.</summary>
	Type = 3,

	/// <summary>Past one of the bounds of <see cref="QueryOptions"/>.</summary>
	Limit = 4,

	/// <summary>A value missing, of a type that does not fit, or out of its range.</summary>
	Parameter = 5,

	/// <summary>A division by zero in a part of the query that reads no row.</summary>
	DivisionByZero = 6,

	/// <summary>An overflow in a part of the query that reads no row.</summary>
	Overflow = 7,
}

/// <summary>
/// One error of a query text or of its values. It speaks the language's words only — the names the text
/// and the model use, the language's types — and is meant to be shown to whoever wrote the text.
/// </summary>
public sealed class QueryError
{
	internal QueryError(QueryErrorCode code, string message, int? position)
	{
		Code     = code;
		Message  = message;
		Position = position;
	}

	/// <summary>What kind of error it is.</summary>
	public QueryErrorCode Code { get; }

	/// <summary>What is wrong, in a sentence.</summary>
	public string Message { get; }

	/// <summary>The zero-based offset in the text of the character the error is about, where there is one.</summary>
	public int? Position { get; }

	/// <summary>
	/// The error as a JSON document: <c>{"status":"error","error":{"code":"UnknownName","message":"…","position":31}}</c>,
	/// the code by its name, and <c>"position"</c> (in UTF-16 code units, as JavaScript counts) only where there is one.
	/// It is the document a host answers a refused text with where <see cref="QueryModel{TContext}.ToJsonAsync"/> throws.
	/// </summary>
	public string ToJson()
	{
		return QlJsonDocument.Error(this);
	}
}

/// <summary>A query text or its values were refused. Nothing has run.</summary>
public sealed class QueryException : Exception
{
	internal QueryException(QueryErrorCode code, string message, int? position)
		: base(message)
	{
		Error = new QueryError(code, message, position);
	}

	/// <summary>The error.</summary>
	public QueryError Error { get; }
}

/// <summary>What is worth telling whoever wrote a query that runs as it is.</summary>
public enum QueryWarningCode
{
	/// <summary>A <c>let</c> or a <c>select</c> column that nothing after it reads.</summary>
	UnusedName = 1,
}

/// <summary>One warning about a query text. A warning never stops a query.</summary>
public sealed class QueryWarning
{
	internal QueryWarning(QueryWarningCode code, string message, int? position)
	{
		Code     = code;
		Message  = message;
		Position = position;
	}

	/// <summary>What kind of warning it is.</summary>
	public QueryWarningCode Code { get; }

	/// <summary>What the warning is about, in a sentence.</summary>
	public string Message { get; }

	/// <summary>The zero-based offset in the text of the name the warning is about.</summary>
	public int? Position { get; }
}
