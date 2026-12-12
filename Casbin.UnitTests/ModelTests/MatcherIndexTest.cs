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
using Casbin.Functions;
using Casbin.Model;
using Xunit;

namespace Casbin.UnitTests.ModelTests;

public class MatcherIndexTest
{
    private const string RequestText = @"
[request_definition]
r = sub, obj, act

[policy_definition]
p = sub, obj, act, eft

[role_definition]
g = _, _
g2 = _, _
";

    private const string PriorityRequestText = @"
[request_definition]
r = sub, obj, act

[policy_definition]
p = priority, sub, obj, act, eft

[role_definition]
g = _, _
g2 = _, _
";

    private const string DomainText = @"
[request_definition]
r = sub, dom, obj, act

[policy_definition]
p = sub, dom, obj, act, eft

[role_definition]
g = _, _, _

[policy_effect]
e = some(where (p.eft == allow)) && !some(where (p.eft == deny))

[matchers]
m = g(r.sub, p.sub, r.dom) && r.dom == p.dom && r.obj == p.obj && r.act == p.act
";

    public enum Kind
    {
        Plain,
        Priority,
        SubjectPriority,
        Pattern,
        Domains,
        DomainPattern
    }

    public static IEnumerable<object[]> Cases()
    {
        yield return Case("rbac", Kind.Plain, true, RequestText + @"
[policy_effect]
e = some(where (p.eft == allow))
[matchers]
m = g(r.sub, p.sub) && r.obj == p.obj && r.act == p.act");
        yield return Case("deny", Kind.Plain, true, RequestText + @"
[policy_effect]
e = some(where (p.eft == allow)) && !some(where (p.eft == deny))
[matchers]
m = g(r.sub, p.sub) && r.obj == p.obj && r.act == p.act");
        yield return Case("deny-override", Kind.Plain, true, RequestText + @"
[policy_effect]
e = !some(where (p.eft == deny))
[matchers]
m = g(r.sub, p.sub) && r.obj == p.obj && r.act == p.act");
        yield return Case("priority", Kind.Plain, true, RequestText + @"
[policy_effect]
e = priority(p.eft) || deny
[matchers]
m = g(r.sub, p.sub) && r.obj == p.obj && r.act == p.act");
        yield return Case("priority-field", Kind.Priority, true, PriorityRequestText + @"
[policy_effect]
e = priority(p.eft) || deny
[matchers]
m = g(r.sub, p.sub) && r.obj == p.obj && r.act == p.act");
        yield return Case("priority-deny-override", Kind.Priority, false, PriorityRequestText + @"
[policy_effect]
e = priority(p.eft) && !some(where (p.eft == deny))
[matchers]
m = g(r.sub, p.sub) && r.obj == p.obj && r.act == p.act");
        yield return Case("subject-priority", Kind.SubjectPriority, true, RequestText + @"
[policy_effect]
e = subjectPriority(p.eft) || deny
[matchers]
m = g(r.sub, p.sub) && r.obj == p.obj && r.act == p.act");
        yield return Case("resource-roles", Kind.Plain, true, RequestText + @"
[policy_effect]
e = some(where (p.eft == allow)) && !some(where (p.eft == deny))
[matchers]
m = g(r.sub, p.sub) && g2(r.obj, p.obj) && r.act == p.act");
        yield return Case("keymatch", Kind.Plain, true, RequestText + @"
[policy_effect]
e = some(where (p.eft == allow))
[matchers]
m = (g(r.sub, p.sub) && keyMatch(r.obj, p.obj)) && regexMatch(r.act, p.act)");
        yield return Case("equality", Kind.Plain, true, RequestText + @"
[policy_effect]
e = some(where (p.eft == allow)) && !some(where (p.eft == deny))
[matchers]
m = p.sub == r.sub && r.obj == p.obj && r.act == p.act");
        yield return Case("disjunction", Kind.Plain, false, RequestText + @"
[policy_effect]
e = some(where (p.eft == allow))
[matchers]
m = g(r.sub, p.sub) && r.obj == p.obj || r.sub == ""u1""");
        yield return Case("pattern", Kind.Pattern, true, RequestText + @"
[policy_effect]
e = some(where (p.eft == allow))
[matchers]
m = g(r.sub, p.sub) && keyMatch(r.obj, p.obj) && r.act == p.act");
        yield return Case("domains", Kind.Domains, true, DomainText);
        yield return Case("domain-pattern", Kind.DomainPattern, true, DomainText);
    }

    private static object[] Case(string name, Kind kind, bool indexed, string model) =>
        new object[] { name, kind, indexed, model };

    [Theory]
    [MemberData(nameof(Cases))]
    public void TestMatcherIndexMatchesFullScan(string name, Kind kind, bool indexed, string model)
    {
        Assert.NotNull(name);
        for (int seed = 0; seed < 3; seed++)
        {
            TestSeed(kind, indexed, model, seed);
        }
    }

    private static void TestSeed(Kind kind, bool indexed, string modelText, int seed)
    {
        bool domains = kind is Kind.Domains or Kind.DomainPattern;
        bool pattern = kind is Kind.Pattern;
        Enforcer e = new(DefaultModel.CreateFromText(modelText));
        e.EnableCache(false);
        if (pattern)
        {
            e.AddNamedMatchingFunc("g", BuiltInFunctions.KeyMatch);
        }

        if (kind is Kind.DomainPattern)
        {
            e.AddNamedDomainMatchingFunc("g", BuiltInFunctions.KeyMatch);
        }

        var random = new Random(seed);
        string Pick(string prefix, int n) => prefix + random.Next(n);

        string Subject()
        {
            if (pattern && random.Next(5) is 0)
            {
                return "r*";
            }

            return random.Next(2) is 0 ? Pick("u", 30) : Pick("r", 20);
        }

        string Domain() => kind is Kind.DomainPattern && random.Next(4) is 0 ? "d*" : Pick("d", 3);

        string[] effects = { "allow", "allow", "allow", "deny", "unknown" };
        string[] acts = { "read", "write", "read|write" };

        List<string> Rule()
        {
            if (domains)
            {
                return new List<string>
                {
                    Subject(), Pick("d", 3), Pick("o", 10), acts[random.Next(2)],
                    effects[random.Next(effects.Length)]
                };
            }

            string obj = Pick("o", 10);
            if (random.Next(4) is 0)
            {
                obj = "/" + Pick("o", 10) + "/*";
            }

            var rule = new List<string> { Subject(), obj, acts[random.Next(acts.Length)], effects[random.Next(effects.Length)] };
            if (kind is Kind.Priority)
            {
                rule.Insert(0, random.Next(1, 20).ToString());
            }

            return rule;
        }

        var rules = new List<List<string>>();
        for (int i = 0; i < 300; i++)
        {
            rules.Add(Rule());
        }

        e.AddPolicies(rules);

        var links = new List<List<string>>();
        // HasLink with a matching function is much slower, so keep the pattern graph small.
        for (int i = 0; i < (pattern ? 30 : 120); i++)
        {
            List<string> link;
            if (kind is Kind.SubjectPriority)
            {
                int role = random.Next(20);
                link = random.Next(5) is 0 && role < 19
                    ? new List<string> { "r" + role, "r" + random.Next(role + 1, 20) }
                    : new List<string> { Pick("u", 30), Pick("r", 20) };
            }
            else
            {
                // Dense role graphs make the full scan slow, as HasLink explores every path.
                link = new List<string> { random.Next(4) is 0 ? Subject() : Pick("u", 30), Pick("r", 20) };
            }

            if (domains)
            {
                link.Add(Domain());
            }

            links.Add(link);
        }

        e.AddGroupingPolicies(links);
        if (domains is false)
        {
            var objectLinks = new List<List<string>>();
            for (int i = 0; i < 10; i++)
            {
                objectLinks.Add(new List<string> { Pick("o", 10), Pick("o", 10) });
            }

            e.AddNamedGroupingPolicies("g2", objectLinks);
        }

        if (kind is Kind.SubjectPriority)
        {
            e.Model.SortPolicy();
        }

        EnforceView view = EnforceContext.Create(e).View;
        Assert.Equal(indexed, MatcherIndex.SupportsView(view) && new MatcherIndex().GetPlanTermCount(e.Model, view) > 0);

        int used = 0;
        for (int i = 0; i < (pattern ? 100 : 200); i++)
        {
            string obj = Pick("o", 10);
            if (random.Next(3) is 0)
            {
                obj = "/" + Pick("o", 10) + "/x";
            }

            string[] request = domains
                ? new[] { Subject(), Pick("d", 3), obj, acts[random.Next(2)] }
                : new[] { Subject(), obj, acts[random.Next(2)] };
            if (random.Next(10) is 0)
            {
                request[0] = "nobody";
            }
            else if (random.Next(50) is 0)
            {
                request[0] = null;
            }

            e.DisableMatcherIndex = true;
            Result want = Enforce(e, request);
            e.DisableMatcherIndex = false;
            Result got = Enforce(e, request);
            Assert.True(want.Equals(got), $"seed {seed}, request {string.Join(", ", request)}: " +
                                          $"full scan {want}, indexed {got}");

            if (GetCandidates(e, request) is not null)
            {
                used++;
            }

            if (random.Next(20) is 0)
            {
                e.RemoveGroupingPolicy(links[random.Next(links.Count)]);
            }

            if (random.Next(20) is 0)
            {
                e.RemovePolicy(rules[random.Next(rules.Count)]);
            }

            if (random.Next(20) is 0)
            {
                List<string> oldRule = rules[random.Next(rules.Count)];
                List<string> newRule = Rule();
                if (e.UpdatePolicy(oldRule, newRule))
                {
                    rules.Add(newRule);
                }
            }

            if (random.Next(40) is 0)
            {
                e.Model.SortPolicy();
            }
        }

        if (indexed && kind is not Kind.Pattern)
        {
            Assert.True(used > 0, $"seed {seed}: the index was never used");
        }
        else
        {
            Assert.Equal(0, used);
        }
    }

    private static Result Enforce(Enforcer e, string[] request)
    {
        try
        {
            (bool allow, IEnumerable<IEnumerable<string>> explains) = request.Length is 4
                ? e.EnforceEx(request[0], request[1], request[2], request[3])
                : e.EnforceEx(request[0], request[1], request[2]);
            return new Result(allow, explains.Select(x => string.Join(", ", x)).ToList(), null);
        }
        catch (Exception ex)
        {
            return new Result(false, new List<string>(), ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static int[] GetCandidates(Enforcer e, string[] request)
    {
        EnforceView view = EnforceContext.Create(e).View;
        if (MatcherIndex.SupportsView(view) is false || request[0] is null)
        {
            return null;
        }

        return request.Length is 4
            ? GetCandidates<RequestValues<string, string, string, string>,
                PolicyValues<string, string, string, string, string>>(e, view,
                Request.CreateValues(request[0], request[1], request[2], request[3]))
            : view.PolicyTokens.Count is 5
                ? GetCandidates<RequestValues<string, string, string>,
                    PolicyValues<string, string, string, string, string>>(e, view,
                    Request.CreateValues(request[0], request[1], request[2]))
                : GetCandidates<RequestValues<string, string, string>,
                    PolicyValues<string, string, string, string>>(e, view,
                    Request.CreateValues(request[0], request[1], request[2]));
    }

    private static int[] GetCandidates<TRequest, TPolicy>(Enforcer e, EnforceView view, TRequest request)
        where TRequest : IRequestValues
        where TPolicy : IPolicyValues
    {
        DefaultPolicyStore.Node node = view.PolicyAssertion.Scan(in request).Node;
        List<IPolicyValues> policy = node.Policy;
        return policy.Count < MatcherIndex.MinPolicySize
            ? null
            : new MatcherIndex().GetCandidates<TRequest, TPolicy>(e.Model, view, in request, node, policy);
    }

    [Fact]
    public void TestMatcherIndexFallbacks()
    {
        string modelText = RequestText + @"
[policy_effect]
e = some(where (p.eft == allow))
[matchers]
m = g(r.sub, p.sub) && r.obj == p.obj && r.act == p.act";
        Enforcer e = new(DefaultModel.CreateFromText(modelText));
        e.EnableCache(false);
        for (int i = 0; i < MatcherIndex.MinPolicySize - 1; i++)
        {
            e.AddPolicy("u" + i, "o" + i, "read", "allow");
        }

        string[] request = { "u1", "o1", "read" };
        Assert.Null(GetCandidates(e, request));

        e.AddPolicy("u15", "o15", "read", "allow");
        Assert.Equal(new[] { 1 }, GetCandidates(e, request));
        Assert.True(Enforce(e, request).Equals(new Result(true, new List<string> { "u1, o1, read, allow" }, null)));

        e.DisableMatcherIndex = true;
        bool want = e.Enforce(1, "o1", "read");
        e.DisableMatcherIndex = false;
        Assert.Equal(want, e.Enforce(1, "o1", "read"));

        // The store rejects such rules, so add one behind its back.
        EnforceView view = EnforceContext.Create(e).View;
        view.PolicyAssertion.Scan(Request.CreateValues("u1", "o1", "read")).Node.Policy
            .Add(Policy.ValuesFrom(new[] { "u1", "o1" }));
        Assert.Null(GetCandidates(e, request));
        e.DisableMatcherIndex = true;
        Result wantShort = Enforce(e, request);
        e.DisableMatcherIndex = false;
        Assert.True(wantShort.Equals(Enforce(e, request)), wantShort.ToString());
    }

    [Fact]
    public void TestSplitTopLevelConjuncts()
    {
        Assert.Equal(new[] { "g(r.sub, p.sub)", "r.obj == p.obj" },
            MatcherIndex.SplitTopLevelConjuncts("g(r.sub, p.sub) && r.obj == p.obj"));
        Assert.Equal(new[] { "(a && b)", "keyMatch(r.obj, \"x&&y\")" },
            MatcherIndex.SplitTopLevelConjuncts("(a && b) && keyMatch(r.obj, \"x&&y\")"));
        Assert.Equal(new[] { "a", "\"x||y\"" }, MatcherIndex.SplitTopLevelConjuncts("a && \"x||y\""));
        Assert.Null(MatcherIndex.SplitTopLevelConjuncts("a && b || c"));
        Assert.Null(MatcherIndex.SplitTopLevelConjuncts("a ? b : c"));
        Assert.Null(MatcherIndex.SplitTopLevelConjuncts("a ?? b"));
        Assert.Equal("a && b", MatcherIndex.TrimOuterParentheses("((a && b))"));
        Assert.Equal("(a) && (b)", MatcherIndex.TrimOuterParentheses("(a) && (b)"));
    }

    private sealed class Result
    {
        public Result(bool allow, List<string> explains, string error)
        {
            Allow = allow;
            Explains = explains;
            Error = error;
        }

        private bool Allow { get; }
        private List<string> Explains { get; }
        private string Error { get; }

        public bool Equals(Result other) =>
            Allow == other.Allow && Explains.SequenceEqual(other.Explains) && Error == other.Error;

        public override string ToString() => $"{Allow} [{string.Join("; ", Explains)}] {Error}";
    }
}
