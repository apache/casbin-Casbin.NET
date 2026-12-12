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
using System.Threading;
using Casbin.Caching;
using Casbin.Functions;
using Casbin.Model;
using DynamicExpresso;
#if !NET452
using Microsoft.Extensions.Logging;
#endif

namespace Casbin.Evaluation;

internal class ExpressionHandler : IExpressionHandler
{
    private readonly FunctionMap _functionMap = FunctionMap.LoadFunctionMap();
    private IExpressionCachePool _cachePool = new ExpressionCachePool();
#if !NET452
    private readonly Interpreter _interpreter;
#else
    private Interpreter _interpreter;
#endif

    private bool TryCompile { get; set; } = true;

#if !NET452
    internal ILogger Logger { get; set; }
#endif

    public ExpressionHandler()
    {
        _interpreter = CreateInterpreter();
    }

    public IDictionary<string, Parameter> Parameters { get; }
        = new Dictionary<string, Parameter>();

    public void SetFunction(string name, Delegate function)
    {
#if !NET452
        _interpreter.SetFunction(name, function);
#else
        List<Identifier> identifiers = new();
        bool exist = false;
        foreach (var identifier in _interpreter.Identifiers)
        {
            if (identifier.Name == name)
            {
                exist = true;
                continue;
            }
            identifiers.Add(identifier);
        }

        if (exist is false)
        {
            _interpreter.SetFunction(name, function);
            return;
        }

        var interpreter = new Interpreter();
        interpreter.SetIdentifiers(identifiers);
        interpreter.SetFunction(name, function);
        Interlocked.Exchange(ref _interpreter, interpreter);
#endif
        ExpressionCachePool cachePool = new ExpressionCachePool();
        Interlocked.Exchange(ref _cachePool, cachePool);
    }

    public bool Invoke<TRequest, TPolicy>(in EnforceContext context, string expressionString, in TRequest request,
        in TPolicy policy)
        where TRequest : IRequestValues
        where TPolicy : IPolicyValues
    {
        if (context.View.SupportGeneric is false)
        {
            return InvokeCompiled<IRequestValues, IPolicyValues>(in context, expressionString, request, policy);
        }

        return InvokeCompiled(in context, expressionString, in request, in policy);
    }

    private bool InvokeCompiled<TRequest, TPolicy>(in EnforceContext context, string expressionString,
        in TRequest request, in TPolicy policy)
        where TRequest : IRequestValues
        where TPolicy : IPolicyValues
    {
        if (_cachePool.TryGetFunc(expressionString, out Func<TRequest, TPolicy, bool> genericFunc))
        {
            return genericFunc is not null && genericFunc(request, policy);
        }

        if (TryCompile is false)
        {
            genericFunc = CompileExpression<TRequest, TPolicy>(in context, expressionString);
            _cachePool.SetFunc(expressionString, genericFunc);
            return genericFunc(request, policy);
        }

        if (TryCompileExpression(in context, expressionString, out genericFunc) is false)
        {
            _cachePool.SetFunc(expressionString, genericFunc);
            return false;
        }
        _cachePool.SetFunc(expressionString, genericFunc);
        return genericFunc(request, policy);
    }

    private Func<TRequest, TPolicy, bool> CompileExpression<TRequest, TPolicy>(in EnforceContext context,
        string expressionString)
        where TRequest : IRequestValues
        where TPolicy : IPolicyValues
    {
        return _interpreter.ParseAsDelegate<Func<TRequest, TPolicy, bool>>(expressionString,
            context.View.RequestType, context.View.PolicyType);
    }

    private bool TryCompileExpression<TRequest, TPolicy>(in EnforceContext context,
        string expressionString, out Func<TRequest, TPolicy, bool> func)
        where TRequest : IRequestValues
        where TPolicy : IPolicyValues
    {
        try
        {
            func = CompileExpression<TRequest, TPolicy>(in context, expressionString);
        }
        catch (Exception e)
        {
            func = null;
#if !NET452
            Logger?.LogWarning(e, "Failed to compile the expression \"{ExpressionString}\".", expressionString);
#endif
            return false;
        }
        return true;
    }

    private Interpreter CreateInterpreter()
    {
        var interpreter = new Interpreter();
        // TODO: Auto deconstruct can not support .NET 4.5.2
        foreach (KeyValuePair<string, Delegate> functionKeyValue in _functionMap.FunctionDict)
        {
            interpreter.SetFunction(functionKeyValue.Key, functionKeyValue.Value);
        }

        return interpreter;
    }
}
