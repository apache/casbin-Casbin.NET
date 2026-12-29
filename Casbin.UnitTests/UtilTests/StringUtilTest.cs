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

using System.Collections.Generic;
using Casbin.Util;
using Xunit;

namespace Casbin.UnitTests.UtilTests;

public class StringUtilTest
{
    public static IEnumerable<object[]> RemoveCommentsTestData =
    [
        ["r.act == p.act", "r.act == p.act # comments"],
        ["r.act == p.act", "r.act == p.act#comments"],
        ["r.act == p.act", "r.act == p.act###"], ["", "### comments"],
        ["r.act == p.act", "r.act == p.act"],
        ["r.act == \"#write\"", "r.act == \"#write\" # comments"],
        ["r.obj == 'a#b' && r.act == \"c\\\"#d\"", "r.obj == 'a#b' && r.act == \"c\\\"#d\"#comments"]
    ];

    public static IEnumerable<object[]> ReplaceEvalTestData =
    [
        [
            "eval(rule1)", "(a == b)",
            new Dictionary<string, string> { ["rule1"] = "a == b" }],
        [
            "eval(rule1) && c && d", "(a == b) && c && d",
            new Dictionary<string, string> { ["rule1"] = "a == b" }
        ],
        [
            "eval(rule1)", "eval(rule1)", null
        ],
        [
            "eval(rule1) && c && d", "eval(rule1) && c && d", null
        ],
        [
            "eval(rule1) || eval(rule2)", "(a == b) || (a == c)",
            new Dictionary<string, string> { ["rule1"] = "a == b", ["rule2"] = "a == c" }
        ],
        [
            "eval(rule1) || eval(rule2) && c && d", "(a == b) || (a == c) && c && d",
            new Dictionary<string, string> { ["rule1"] = "a == b", ["rule2"] = "a == c" }
        ],
        [
            "eval(rule1) || eval(rule2)", "(a == b) || eval(rule2)",
            new Dictionary<string, string> { ["rule1"] = "a == b" }
        ],
        [
            "eval(rule1) || eval(rule2) && c && d", "(a == b) || eval(rule2) && c && d",
            new Dictionary<string, string> { ["rule1"] = "a == b" }
        ],
        [
            "eval(rule1) || eval(rule2)", "eval(rule1) || (a == c)",
            new Dictionary<string, string> { ["rule2"] = "a == c" }
        ],
        [
            "eval(rule1) || eval(rule2) && c && d", "eval(rule1) || (a == c) && c && d",
            new Dictionary<string, string> { ["rule2"] = "a == c" }
        ],
        [
            "eval(rule1) || eval(rule2)", "eval(rule1) || eval(rule2)", null
        ],
        [
            "eval(rule1) || eval(rule2) && c && d", "eval(rule1) || eval(rule2) && c && d", null
        ]
    ];

    public static IEnumerable<object[]> ReplaceInListOperatorTestData =
    [
        ["r.obj in (\"a\", \"b\")", "(r.obj == \"a\" || r.obj == \"b\")"],
        ["r.obj in [\"a\", \"b\"]", "(r.obj == \"a\" || r.obj == \"b\")"],
        ["r.obj in (\"a\")", "(r.obj == \"a\")"],
        ["r.obj in (\"a,b\", \"c\")", "(r.obj == \"a,b\" || r.obj == \"c\")"],
        ["r.obj in (\"a, \\\"b,c\\\"\", \"d\")", "(r.obj == \"a, \\\"b,c\\\"\" || r.obj == \"d\")"],
        ["r.obj in (\"a\\\\\", \"b\")", "(r.obj == \"a\\\\\" || r.obj == \"b\")"],
        ["r.obj in (\"f(x)\", \"[y]\")", "(r.obj == \"f(x)\" || r.obj == \"[y]\")"],
        ["r.obj in [\"f(x)\", \"[y]\"]", "(r.obj == \"f(x)\" || r.obj == \"[y]\")"],
        ["r.obj in (p.obj)", "r.obj in (p.obj)"]
    ];

    public static IEnumerable<object[]> ReplaceInOperatorTestData =
    [
        ["p.role in r.sub.Roles", "r.sub.Roles.Contains(p.role)"],
        ["r.sub.Id in r.obj.Owners", "r.obj.Owners.Contains(r.sub.Id)"],
        ["(r.sub.Id in r.obj.Owners)", "(r.obj.Owners.Contains(r.sub.Id))"],
        ["( r.sub.Id in r.obj.Owners )", "( r.obj.Owners.Contains(r.sub.Id) )"],
        ["r.obj in (p.obj)", "(p.obj).Contains(r.obj)"],
        ["(r.obj in (p.obj))", "((p.obj).Contains(r.obj))"],
        ["r.sub.Id  in  r.obj.Owners", "r.obj.Owners.Contains(r.sub.Id)"],
        ["(r.sub.Id) in r.obj.Owners", "r.obj.Owners.Contains((r.sub.Id))"],
        [
            "r.sub.Id in r.obj.Owners && p.role in r.sub.Roles",
            "r.obj.Owners.Contains(r.sub.Id) && r.sub.Roles.Contains(p.role)"
        ],
        ["r.sub.Id in r.obj.GetOwners()", "r.obj.GetOwners().Contains(r.sub.Id)"],
        ["r.sub.GetId() in r.obj.Owners", "r.obj.Owners.Contains(r.sub.GetId())"],
        ["r.sub.Id in getOwners(r.sub)", "getOwners(r.sub).Contains(r.sub.Id)"],
        ["r.sub.Id in ((r.obj.Owners))", "((r.obj.Owners)).Contains(r.sub.Id)"],
        ["\"alice\" in r.obj.Owners", "r.obj.Owners.Contains(\"alice\")"],
        ["r.obj == \"a in b\"", "r.obj == \"a in b\""],
        ["r.obj == \"f(x) in y\"", "r.obj == \"f(x) in y\""]
    ];

    [Theory]
    [MemberData(nameof(ReplaceInListOperatorTestData))]
    public void TestReplaceInListOperator(string expressionString, string expected) =>
        Assert.Equal(expected, StringUtil.ReplaceInListOperator(expressionString));

    [Theory]
    [MemberData(nameof(ReplaceInOperatorTestData))]
    public void TestReplaceInOperator(string expressionString, string expected) =>
        Assert.Equal(expected, StringUtil.ReplaceInOperator(expressionString));

    [Theory]
    [MemberData(nameof(RemoveCommentsTestData))]
    public void TestRemoveComments(string except, string actual) => Assert.Equal(except, actual.RemoveComments());

    [Theory]
    [MemberData(nameof(ReplaceEvalTestData))]
    public void TestReplaceEval(
        string oldExpressionString,
        string newExpressionString,
        IDictionary<string, string> rules) =>
        Assert.Equal(newExpressionString, StringUtil.ReplaceEval(oldExpressionString, rules));
}
