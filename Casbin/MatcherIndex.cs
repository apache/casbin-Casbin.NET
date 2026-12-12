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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Casbin.Effect;
using Casbin.Model;
using Casbin.Rbac;

namespace Casbin;

/// <summary>
/// MatcherIndex finds the policy rules that the matcher can match for a request, so that
/// enforce evaluates only those rules instead of every rule.
/// </summary>
internal sealed class MatcherIndex
{
    // Scanning fewer rules costs less than finding the candidates.
    internal const int MinPolicySize = 16;

    private const int MaxCachedPlans = 1000;
    private static readonly int[] NoCandidates = new int[0];

    private static readonly Regex CallRegex = new(
        @"^([A-Za-z_][A-Za-z0-9_]*)\s*\(\s*([A-Za-z0-9_.]+)\s*,\s*([A-Za-z0-9_.]+)\s*" +
        @"(?:,\s*(""[^""\\]*""|'[^'\\]*'|[A-Za-z0-9_.]+)\s*)?\)$", RegexOptions.Compiled);

    private static readonly Regex EqualRegex = new(@"^([A-Za-z0-9_.]+)\s*==\s*([A-Za-z0-9_.]+)$",
        RegexOptions.Compiled);

    private readonly ConcurrentDictionary<string, Plan> _plans = new();

    internal void Clear() => _plans.Clear();

    internal static bool SupportsView(EnforceView view) =>
        view.HasEval is false && view.SupportGeneric && view.EffectExpressionType is
            EffectExpressionType.AllowOverride or EffectExpressionType.DenyOverride or
            EffectExpressionType.AllowAndDeny or EffectExpressionType.Priority or
            EffectExpressionType.PriorityAllOverride;

    /// <summary>
    /// Returns, in policy order, the positions in policy of the rules that the matcher can match
    /// for the request, or null when every rule has to be evaluated.
    /// </summary>
    internal int[] GetCandidates<TRequest, TPolicy>(IModel model, EnforceView view, in TRequest request,
        DefaultPolicyStore.Node node, List<IPolicyValues> policy)
        where TRequest : IRequestValues
        where TPolicy : IPolicyValues
    {
        Plan plan = GetPlan(model, view);
        if (plan.Terms.Length is 0)
        {
            return null;
        }

        Func<TRequest, string>[] getters = RequestStringGetters<TRequest>.Getters;
        Dictionary<string, int[]> best = null;
        IReadOnlyList<string> bestNames = null;
        int bestCount = -1;
        foreach (Term term in plan.Terms)
        {
            string name = GetString(getters, term.RequestIndex, request);
            if (name is null)
            {
                return null;
            }

            IReadOnlyList<string> names;
            if (term.GName is null)
            {
                names = new[] { name };
            }
            else
            {
                string domain = null;
                if (term.HasDomain)
                {
                    domain = term.DomainRequest >= 0
                        ? GetString(getters, term.DomainRequest, request)
                        : term.DomainLiteral;
                    if (domain is null)
                    {
                        return null;
                    }
                }

                names = GetLinkedRoles(model, term.GName, name, domain);
                // Later conjuncts may throw for rules this term rejects, so stop here.
                if (names is null)
                {
                    break;
                }
            }

            Dictionary<string, int[]> buckets = node.GetValueIndex<TPolicy>(policy, term.PolicyIndex);
            if (buckets is null)
            {
                return null;
            }

            int count = 0;
            foreach (string n in names)
            {
                if (buckets.TryGetValue(n, out int[] list))
                {
                    count += list.Length;
                }
            }

            if (bestCount is -1 || count < bestCount)
            {
                best = buckets;
                bestNames = names;
                bestCount = count;
            }

            if (bestCount is 0)
            {
                break;
            }
        }

        if (bestCount is -1)
        {
            return null;
        }

        if (bestCount is 0)
        {
            return NoCandidates;
        }

        int[] candidates = null;
        int filled = 0;
        foreach (string n in bestNames)
        {
            if (best.TryGetValue(n, out int[] list) is false)
            {
                continue;
            }

            if (list.Length == bestCount)
            {
                return list;
            }

            candidates ??= new int[bestCount];
            Array.Copy(list, 0, candidates, filled, list.Length);
            filled += list.Length;
        }

        Array.Sort(candidates);
        return candidates;
    }

    internal int GetPlanTermCount(IModel model, EnforceView view) => GetPlan(model, view).Terms.Length;

    private static string GetString<TRequest>(Func<TRequest, string>[] getters, int index, in TRequest request)
    {
        if (getters is null || index >= getters.Length || getters[index] is null)
        {
            return null;
        }

        return getters[index](request);
    }

    private static IReadOnlyList<string> GetLinkedRoles(IModel model, string gName, string name, string domain)
    {
        if (model.Sections.TryGetAssertion(PermConstants.Section.RoleSection, gName,
                out RoleAssertion assertion) is false)
        {
            return null;
        }

        IRoleManager roleManager = assertion.RoleManager;
        if (roleManager is null || roleManager.GetType() != typeof(DefaultRoleManager))
        {
            return null;
        }

        return ((DefaultRoleManager)roleManager).GetLinkedRoles(name, domain);
    }

    private Plan GetPlan(IModel model, EnforceView view)
    {
        string key = view.Matcher ?? string.Empty;
        if (_plans.TryGetValue(key, out Plan plan) && plan.Model == model
                                                 && plan.RequestAssertion == view.RequestAssertion
                                                 && plan.PolicyAssertion == view.PolicyAssertion)
        {
            return plan;
        }

        plan = new Plan(model, view.RequestAssertion, view.PolicyAssertion, Analyze(model, view));
        if (_plans.Count >= MaxCachedPlans)
        {
            _plans.Clear();
        }

        _plans[key] = plan;
        return plan;
    }

    // Analyze returns the terms among the leading conjuncts of the matcher. The full scan evaluates
    // the conjuncts in order and stops at the first false one, so a rule that a term rejects never
    // reaches a later conjunct, and only conjuncts before the first one that is not a term can tell
    // which rules are skipped without changing what is evaluated.
    private static Term[] Analyze(IModel model, EnforceView view)
    {
        var conjuncts = new List<string>();
        if (view.Matcher is null || Flatten(view.Matcher, conjuncts) is false)
        {
            return new Term[0];
        }

        var terms = new List<Term>();
        foreach (string conjunct in conjuncts)
        {
            Term term = ParseTerm(model, view, conjunct);
            if (term is null)
            {
                break;
            }

            terms.Add(term);
        }

        return terms.ToArray();
    }

    private static Term ParseTerm(IModel model, EnforceView view, string conjunct)
    {
        Match match = CallRegex.Match(conjunct);
        if (match.Success)
        {
            string gName = match.Groups[1].Value;
            int requestIndex = GetTokenIndex(view.RequestType, view.RequestAssertion, match.Groups[2].Value);
            int policyIndex = GetTokenIndex(view.PolicyType, view.PolicyAssertion, match.Groups[3].Value);
            if (requestIndex is -1 || policyIndex is -1 ||
                model.Sections.TryGetAssertion(PermConstants.Section.RoleSection, gName,
                    out RoleAssertion _) is false)
            {
                return null;
            }

            Group domain = match.Groups[4];
            if (domain.Success is false)
            {
                return new Term(gName, requestIndex, policyIndex, false, -1, null);
            }

            string domainText = domain.Value;
            if (domainText[0] is '"' or '\'')
            {
                return new Term(gName, requestIndex, policyIndex, true, -1,
                    domainText.Substring(1, domainText.Length - 2));
            }

            int domainRequest = GetTokenIndex(view.RequestType, view.RequestAssertion, domainText);
            return domainRequest is -1
                ? null
                : new Term(gName, requestIndex, policyIndex, true, domainRequest, null);
        }

        match = EqualRegex.Match(conjunct);
        if (match.Success is false)
        {
            return null;
        }

        string left = match.Groups[1].Value;
        string right = match.Groups[2].Value;
        int leftRequest = GetTokenIndex(view.RequestType, view.RequestAssertion, left);
        int rightPolicy = GetTokenIndex(view.PolicyType, view.PolicyAssertion, right);
        if (leftRequest is not -1 && rightPolicy is not -1)
        {
            return new Term(null, leftRequest, rightPolicy, false, -1, null);
        }

        int rightRequest = GetTokenIndex(view.RequestType, view.RequestAssertion, right);
        int leftPolicy = GetTokenIndex(view.PolicyType, view.PolicyAssertion, left);
        return rightRequest is not -1 && leftPolicy is not -1
            ? new Term(null, rightRequest, leftPolicy, false, -1, null)
            : null;
    }

    private static int GetTokenIndex(string type, IReadOnlyAssertion assertion, string token)
    {
        if (assertion?.Tokens is null || token.Length <= type.Length + 1 || token[type.Length] is not '.' ||
            string.CompareOrdinal(token, 0, type, 0, type.Length) is not 0)
        {
            return -1;
        }

        return assertion.Tokens.TryGetValue(token.Substring(type.Length + 1), out int index) ? index : -1;
    }

    // Flatten appends the conjuncts of expression in evaluation order, descending into conjuncts
    // wrapped in parentheses. It returns false when the matcher is not a conjunction.
    private static bool Flatten(string expression, List<string> conjuncts)
    {
        List<string> parts = SplitTopLevelConjuncts(expression);
        if (parts is null)
        {
            return false;
        }

        foreach (string part in parts)
        {
            string inner = TrimOuterParentheses(part);
            List<string> innerParts = SplitTopLevelConjuncts(inner);
            if (innerParts is not null && innerParts.Count > 1)
            {
                Flatten(inner, conjuncts);
            }
            else
            {
                conjuncts.Add(inner);
            }
        }

        return true;
    }

    // SplitTopLevelConjuncts splits expression at the && operators outside brackets and string
    // literals. It returns null when an operator with a lower precedence than && appears at the
    // top level.
    internal static List<string> SplitTopLevelConjuncts(string expression)
    {
        var conjuncts = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < expression.Length; i++)
        {
            switch (expression[i])
            {
                case '"':
                case '\'':
                    i = GetStringEnd(expression, i);
                    if (i is -1)
                    {
                        return null;
                    }

                    break;
                case '(':
                case '[':
                case '{':
                    depth++;
                    break;
                case ')':
                case ']':
                case '}':
                    if (--depth < 0)
                    {
                        return null;
                    }

                    break;
                case '&':
                    if (depth is 0 && i + 1 < expression.Length && expression[i + 1] is '&')
                    {
                        conjuncts.Add(expression.Substring(start, i - start).Trim());
                        i++;
                        start = i + 1;
                    }

                    break;
                case '|':
                    if (depth is 0 && i + 1 < expression.Length && expression[i + 1] is '|')
                    {
                        return null;
                    }

                    break;
                case '?':
                case ':':
                    if (depth is 0)
                    {
                        return null;
                    }

                    break;
            }
        }

        if (depth is not 0)
        {
            return null;
        }

        conjuncts.Add(expression.Substring(start).Trim());
        return conjuncts;
    }

    // TrimOuterParentheses removes parentheses that enclose the whole expression.
    internal static string TrimOuterParentheses(string expression)
    {
        while (expression.Length >= 2 && expression[0] is '(' && expression[expression.Length - 1] is ')')
        {
            int depth = 0;
            for (int i = 0; i < expression.Length - 1; i++)
            {
                char c = expression[i];
                if (c is '"' or '\'')
                {
                    i = GetStringEnd(expression, i);
                    if (i is -1)
                    {
                        return expression;
                    }
                }
                else if (c is '(')
                {
                    depth++;
                }
                else if (c is ')')
                {
                    depth--;
                }

                if (depth is 0)
                {
                    return expression;
                }
            }

            expression = expression.Substring(1, expression.Length - 2).Trim();
        }

        return expression;
    }

    // GetStringEnd returns the position of the quote that closes the string literal starting at
    // start, or -1 if it is not closed.
    private static int GetStringEnd(string expression, int start)
    {
        char quote = expression[start];
        for (int i = start + 1; i < expression.Length; i++)
        {
            char c = expression[i];
            if (c is '\\')
            {
                i++;
            }
            else if (c == quote)
            {
                return i;
            }
        }

        return -1;
    }

    private sealed class Plan
    {
        internal Plan(IModel model, IReadOnlyAssertion requestAssertion, PolicyAssertion policyAssertion,
            Term[] terms)
        {
            Model = model;
            RequestAssertion = requestAssertion;
            PolicyAssertion = policyAssertion;
            Terms = terms;
        }

        internal IModel Model { get; }
        internal IReadOnlyAssertion RequestAssertion { get; }
        internal PolicyAssertion PolicyAssertion { get; }
        internal Term[] Terms { get; }
    }

    // A term is a leading conjunct that is true only for rules whose policy field holds one of a
    // known set of names: g(r.x, p.y[, domain]) only for the roles linked to r.x, and r.x == p.y
    // only for r.x itself.
    private sealed class Term
    {
        internal Term(string gName, int requestIndex, int policyIndex, bool hasDomain, int domainRequest,
            string domainLiteral)
        {
            GName = gName;
            RequestIndex = requestIndex;
            PolicyIndex = policyIndex;
            HasDomain = hasDomain;
            DomainRequest = domainRequest;
            DomainLiteral = domainLiteral;
        }

        internal string GName { get; }
        internal int RequestIndex { get; }
        internal int PolicyIndex { get; }
        internal bool HasDomain { get; }
        internal int DomainRequest { get; }
        internal string DomainLiteral { get; }
    }

    // RequestStringGetters reads the request values whose static type is string, so that a value
    // the matcher does not see as a string is never looked up in the index.
    private static class RequestStringGetters<TRequest>
    {
        internal static readonly Func<TRequest, string>[] Getters = Create();

        private static Func<TRequest, string>[] Create()
        {
            Type type = typeof(TRequest);
            if (type.IsGenericType is false)
            {
                return null;
            }

            Type definition = type.GetGenericTypeDefinition();
            Type[] arguments = type.GetGenericArguments();
            bool isList = definition == typeof(ListRequestValues<>);
            bool isTuple = definition.Assembly == typeof(RequestValues).Assembly &&
                           definition.Name.StartsWith("RequestValues`", StringComparison.Ordinal);
            if (isList is false && isTuple is false)
            {
                return null;
            }

            int count = isList ? 14 : arguments.Length;
            var getters = new Func<TRequest, string>[count];
            ParameterExpression parameter = Expression.Parameter(type, "request");
            for (int i = 0; i < count; i++)
            {
                if ((isList ? arguments[0] : arguments[i]) != typeof(string))
                {
                    continue;
                }

                getters[i] = Expression.Lambda<Func<TRequest, string>>(
                    Expression.Property(parameter, "Value" + (i + 1)), parameter).Compile();
            }

            return getters;
        }
    }
}
