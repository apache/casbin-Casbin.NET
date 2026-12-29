// Licensed to the Apache Software Foundation (ASF) under one
// or more contributor license agreements.  See the NOTICE file
// distributed with this work for additional information
// regarding copyright ownership.  The ASF licenses this file
// to you under the Apache License, Version 2.0 (the
// "License"); you may not use this file except in compliance
// with the License.  You may obtain a copy of the License at
//
//   https://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing,
// software distributed under the License is distributed on an
// "AS IS" BASIS, WITHOUT WARRANTIES OR CONDITIONS OF ANY
// KIND, either express or implied.  See the License for the
// specific language governing permissions and limitations
// under the License.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Casbin.Util
{
    internal static class StringUtil
    {
        private static readonly Regex s_evalRegex = new(@"\beval\((?<rule>[^)]*)\)");
        private static readonly Regex s_inListOperatorRegex = new(@"([a-zA-Z0-9_.]+)\s+in\s+(?:\(((?:""(?:[^""\\]|\\.)*""|[^()""])*)\)|\[((?:""(?:[^""\\]|\\.)*""|[^\[\]""])*)\])");

        /// <summary>
        /// Removes the comments starting with # in the text.
        /// </summary>
        /// <param name="line">a line in the model.</param>
        /// <returns>The line without comments.</returns>
        internal static string RemoveComments(this string line)
        {
            int pos = IndexOfOutsideStringLiterals(line, PermConstants.PolicyCommentChar);
            if (pos is -1)
            {
                return line;
            }
            return line.Substring(0, pos).Trim();
        }

        /// <summary>
        /// Gets the index of the first of the given characters that is not inside a quoted string literal.
        /// </summary>
        /// <param name="text"></param>
        /// <param name="chars"></param>
        /// <returns>The index, or -1 when there is none.</returns>
        internal static int IndexOfOutsideStringLiterals(string text, params char[] chars)
        {
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c is '"' or '\'')
                {
                    i = GetStringLiteralEnd(text, i) - 1;
                    continue;
                }

                if (Array.IndexOf(chars, c) is not -1)
                {
                    return i;
                }
            }
            return -1;
        }

        /// <summary>
        /// Replaces the matches of regex that are not inside a quoted string literal.
        /// </summary>
        /// <param name="text"></param>
        /// <param name="regex"></param>
        /// <param name="replacement"></param>
        /// <returns></returns>
        internal static string ReplaceOutsideStringLiterals(string text, Regex regex, string replacement)
        {
            List<KeyValuePair<int, int>> literals = GetStringLiteralRanges(text);
            if (literals.Count is 0)
            {
                return regex.Replace(text, replacement);
            }

            return regex.Replace(text, match =>
                literals.Any(literal => match.Index >= literal.Key && match.Index < literal.Value)
                    ? match.Value
                    : replacement);
        }

        /// <summary>
        /// Gets the start and the end (exclusive) of each quoted string literal in the text.
        /// </summary>
        /// <param name="text"></param>
        /// <returns></returns>
        internal static List<KeyValuePair<int, int>> GetStringLiteralRanges(string text)
        {
            List<KeyValuePair<int, int>> ranges = new();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] is not '"' and not '\'')
                {
                    continue;
                }

                int end = GetStringLiteralEnd(text, i);
                ranges.Add(new KeyValuePair<int, int>(i, end));
                i = end - 1;
            }
            return ranges;
        }

        /// <summary>
        /// Gets the index just past the string literal that starts at the given index,
        /// or the length of the text when the literal is not closed.
        /// </summary>
        /// <param name="text"></param>
        /// <param name="start"></param>
        /// <returns></returns>
        internal static int GetStringLiteralEnd(string text, int start)
        {
            char quote = text[start];
            for (int i = start + 1; i < text.Length; i++)
            {
                if (text[i] is '\\')
                {
                    i++;
                    continue;
                }

                if (text[i] == quote)
                {
                    return i + 1;
                }
            }
            return text.Length;
        }

        /// <summary>
        /// Determines whether matcher contains eval function
        /// </summary>
        /// <param name="expressString"></param>
        /// <returns></returns>
        internal static bool HasEval(string expressString)
        {
            return s_evalRegex.IsMatch(expressString);
        }

        /// <summary>
        /// Tries get rule names of eval function
        /// </summary>
        /// <param name="expressString"></param>
        /// <param name="evalRuleNames"></param>
        /// <returns></returns>
        internal static bool TryGetEvalRuleNames(string expressString, out IEnumerable<string> evalRuleNames)
        {
            MatchCollection matches = s_evalRegex.Matches(expressString);
            int matchCount = matches.Count;
            if (matchCount is 0)
            {
                evalRuleNames = null;
                return false;
            }
            string[] rules = new string[matchCount];
            for (int i = 0; i < matchCount; i++)
            {
                GroupCollection group = matches[i].Groups;
                if (group.Count < 2)
                {
                    evalRuleNames = null;
                    return false;
                }
                rules[i] = group[1].Value;
            }
            evalRuleNames = rules;
            return true;
        }

        /// <summary>
        /// Replace eval function with the value of its eval rule
        /// </summary>
        /// <param name="expressStringWithEvalRule"></param>
        /// <param name="rules"></param>
        /// <returns></returns>
        internal static string ReplaceEval(string expressStringWithEvalRule, IDictionary<string, string> rules)
        {
            if (rules is null)
            {
                return expressStringWithEvalRule;
            }

            return s_evalRegex.Replace(expressStringWithEvalRule, match =>
            {
                GroupCollection matchGroups = match.Groups;
                int subMatchCount = matchGroups.Count - 1;
                if (subMatchCount is 0 || rules.TryGetValue(
                    matchGroups[1].Value, out string rule) is false)
                {
                    return match.Value;
                }
                return "(" + rule + ")";
            });
        }

        /// <summary>
        /// Replace in operator with function "Contains".
        /// </summary>
        /// <param name="expressString"></param>
        /// <returns></returns>
        internal static string ReplaceInOperator(string expressString)
        {
            if (string.IsNullOrEmpty(expressString))
            {
                return expressString;
            }

            List<InReplacement> replacements = new();
            int index = 0;
            int lastReplacementEnd = 0;
            while (index < expressString.Length)
            {
                char current = expressString[index];
                if (current is '"' or '\'')
                {
                    int literalEnd = GetStringLiteralEnd(expressString, index);
                    index = literalEnd > index ? literalEnd : index + 1;
                    continue;
                }

                if (IsInOperator(expressString, index) &&
                    TryParseLeftOperand(expressString, index, out int leftStart, out int leftEnd) &&
                    TryParseRightOperand(expressString, index + 2, out int rightStart, out int rightEnd) &&
                    leftStart >= lastReplacementEnd)
                {
                    string left = expressString.Substring(leftStart, leftEnd - leftStart);
                    string right = expressString.Substring(rightStart, rightEnd - rightStart);
                    replacements.Add(new InReplacement(leftStart, rightEnd, right + ".Contains(" + left + ")"));
                    lastReplacementEnd = rightEnd;
                    index = rightEnd;
                    continue;
                }

                index++;
            }

            if (replacements.Count is 0)
            {
                return expressString;
            }

            StringBuilder builder = new(expressString.Length + replacements.Count * 16);
            int position = 0;
            foreach (InReplacement replacement in replacements)
            {
                builder.Append(expressString, position, replacement.Start - position);
                builder.Append(replacement.Value);
                position = replacement.End;
            }
            builder.Append(expressString, position, expressString.Length - position);
            return builder.ToString();
        }

        private static bool IsInOperator(string text, int index)
        {
            return text[index] is 'i' && index + 1 < text.Length && text[index + 1] is 'n'
                && index > 0 && index + 2 < text.Length
                && char.IsWhiteSpace(text[index - 1]) && char.IsWhiteSpace(text[index + 2]);
        }

        private static bool IsOperandChar(char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9') || c == '_' || c == '.';
        }

        private static bool TryParseLeftOperand(string text, int inIndex, out int start, out int end)
        {
            int i = inIndex - 1;
            while (i >= 0 && char.IsWhiteSpace(text[i]))
            {
                i--;
            }

            end = i + 1;
            while (i >= 0)
            {
                char c = text[i];
                if (c is '"' or '\'')
                {
                    int literalStart = FindStringLiteralStart(text, i);
                    if (literalStart < 0)
                    {
                        break;
                    }
                    i = literalStart - 1;
                    break;
                }

                if (c is ')')
                {
                    int openIndex = FindMatchingOpenParenthesis(text, i);
                    if (openIndex < 0)
                    {
                        break;
                    }
                    i = openIndex - 1;
                    continue;
                }

                if (IsOperandChar(c))
                {
                    i--;
                    continue;
                }

                break;
            }

            start = i + 1;
            return start < end;
        }

        private static bool TryParseRightOperand(string text, int inEnd, out int start, out int end)
        {
            int i = inEnd;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            start = i;
            while (i < text.Length)
            {
                char c = text[i];
                if (c is '"' or '\'')
                {
                    int literalEnd = GetStringLiteralEnd(text, i);
                    i = literalEnd > i ? literalEnd : i + 1;
                    break;
                }

                if (c is '(')
                {
                    int closeIndex = FindMatchingCloseParenthesis(text, i);
                    if (closeIndex < 0)
                    {
                        break;
                    }
                    i = closeIndex + 1;
                    continue;
                }

                if (IsOperandChar(c))
                {
                    i++;
                    continue;
                }

                break;
            }

            end = i;
            return start < end;
        }

        private static int FindMatchingOpenParenthesis(string text, int closeIndex)
        {
            int depth = 0;
            for (int i = closeIndex; i >= 0; i--)
            {
                char c = text[i];
                if (c is '"' or '\'')
                {
                    int literalStart = FindStringLiteralStart(text, i);
                    if (literalStart >= 0)
                    {
                        i = literalStart;
                    }
                    continue;
                }

                if (c is ')')
                {
                    depth++;
                }
                else if (c is '(')
                {
                    depth--;
                    if (depth is 0)
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        private static int FindMatchingCloseParenthesis(string text, int openIndex)
        {
            int depth = 0;
            for (int i = openIndex; i < text.Length; i++)
            {
                char c = text[i];
                if (c is '"' or '\'')
                {
                    i = GetStringLiteralEnd(text, i) - 1;
                    continue;
                }

                if (c is '(')
                {
                    depth++;
                }
                else if (c is ')')
                {
                    depth--;
                    if (depth is 0)
                    {
                        return i;
                    }
                }
            }
            return -1;
        }

        private static int FindStringLiteralStart(string text, int endIndex)
        {
            char quote = text[endIndex];
            for (int i = endIndex - 1; i >= 0; i--)
            {
                if (text[i] != quote || IsEscaped(text, i))
                {
                    continue;
                }
                return i;
            }
            return -1;
        }

        private static bool IsEscaped(string text, int index)
        {
            int backslashCount = 0;
            for (int i = index - 1; i >= 0 && text[i] == '\\'; i--)
            {
                backslashCount++;
            }
            return (backslashCount & 1) == 1;
        }

        private readonly struct InReplacement
        {
            public InReplacement(int start, int end, string value)
            {
                Start = start;
                End = end;
                Value = value;
            }

            public int Start { get; }
            public int End { get; }
            public string Value { get; }
        }

        /// <summary>
        /// Replace in operator with a literal list, such as "a in ('b', 'c')", with "(a == 'b' || a == 'c')".
        /// </summary>
        /// <param name="expressString"></param>
        /// <returns></returns>
        internal static string ReplaceInListOperator(string expressString)
        {
            return s_inListOperatorRegex.Replace(expressString, match =>
            {
                string item = match.Groups[1].Value;
                string list = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
                List<string> values = SplitListValues(list);
                if (values.Count < 2 && (values.Count is 0 || values[0].StartsWith("\"") is false))
                {
                    return match.Value;
                }

                return "(" + string.Join(" || ", values.Select(value => item + " == " + value)) + ")";
            });
        }

        private static List<string> SplitListValues(string list)
        {
            List<string> values = new();
            int start = 0;
            bool inQuotes = false;
            for (int i = 0; i < list.Length; i++)
            {
                switch (list[i])
                {
                    case '\\' when inQuotes:
                        i++;
                        break;
                    case '"':
                        inQuotes = !inQuotes;
                        break;
                    case ',' when inQuotes is false:
                        AddValue(list.Substring(start, i - start));
                        start = i + 1;
                        break;
                }
            }

            AddValue(list.Substring(start));
            return values;

            void AddValue(string value)
            {
                value = value.Trim();
                if (value.Length is not 0)
                {
                    values.Add(value);
                }
            }
        }
    }
}
