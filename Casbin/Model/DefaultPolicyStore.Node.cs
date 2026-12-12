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
using System.Threading;

namespace Casbin.Model;

public partial class DefaultPolicyStore
{
    internal class Node
    {
        private readonly PolicyAssertion _assertion;

        public List<IPolicyValues> Policy = new();
        public Node(PolicyAssertion assertion) => _assertion = assertion;
        public HashSet<string> PolicyTextSet { get; } = new();
        public ReaderWriterLockSlim Lock { get; } = new();
        public int RequiredValuesCount => _assertion.Tokens.Count;

        private long _version;
        private ValueIndex[] _valueIndexes;
        private readonly object _valueIndexLock = new();

        public Iterator Iterate() => new(this);

        public IEnumerable<IPolicyValues> GetPolicy()
        {
            Iterator iterator = new(this);
            List<IPolicyValues> policyList = new();
            while (iterator.GetNext(out IPolicyValues policyValues))
            {
                policyList.Add(policyValues);
            }

            return policyList;
        }

        public IReadOnlyList<IPolicyValues> SetPolicy(List<IPolicyValues> valuesList)
        {
            Lock.EnterWriteLock();
            try
            {
                List<IPolicyValues> oldPolicy = Policy;
                Policy = valuesList;
                PolicyTextSet.Clear();
                foreach (IPolicyValues values in valuesList)
                {
                    PolicyTextSet.Add(PolicyValues.ToKey(values));
                }

                Changed();
                return oldPolicy;
            }
            finally
            {
                Lock.ExitWriteLock();
            }
        }

        public List<IPolicyValues> RemoveFilteredPolicy(Func<IPolicyValues, bool> match)
        {
            Lock.EnterWriteLock();
            try
            {
                var newPolicy = new List<IPolicyValues>();
                List<IPolicyValues> removed = null;
                foreach (IPolicyValues values in Policy)
                {
                    if (match(values) is false)
                    {
                        newPolicy.Add(values);
                        continue;
                    }

                    removed ??= new List<IPolicyValues>();
                    removed.Add(values);
                    PolicyTextSet.Remove(PolicyValues.ToKey(values));
                }

                if (removed is not null)
                {
                    Policy = newPolicy;
                    Changed();
                }

                return removed;
            }
            finally
            {
                Lock.ExitWriteLock();
            }
        }

        public bool ContainsPolicy(IPolicyValues values)
        {
            Lock.EnterReadLock();
            try
            {
                return PolicyTextSet.Contains(PolicyValues.ToKey(values));
            }
            finally
            {
                Lock.ExitReadLock();
            }
        }

        public bool ValidatePolicy(IPolicyValues values)
        {
            if (_assertion.Section is PermConstants.Section.RoleSection)
            {
                return RequiredValuesCount <= values.Count;
            }

            return RequiredValuesCount == values.Count;
        }

        public bool TryAddPolicy(IPolicyValues values)
        {
            if (ValidatePolicy(values) is false)
            {
                return false;
            }

            if (ContainsPolicy(values))
            {
                return false;
            }

            if (_assertion.TryGetPriorityIndex(out int index))
            {
                return TryAddPolicyByPriority(values, index);
            }

            Lock.EnterWriteLock();
            try
            {
                Policy.Add(values);
                PolicyTextSet.Add(PolicyValues.ToKey(values));
                Changed();
            }
            finally
            {
                Lock.ExitWriteLock();
            }

            return true;
        }

        public bool TryUpdatePolicy(IPolicyValues oldValues, IPolicyValues newValues)
        {
            if (ValidatePolicy(newValues) is false)
            {
                return false;
            }

            if (ContainsPolicy(oldValues) is false)
            {
                return false;
            }

            Lock.EnterWriteLock();
            try
            {
                for (int i = 0; i < Policy.Count; i++)
                {
                    IPolicyValues v = Policy[i];
                    if (v.Equals(oldValues) is false)
                    {
                        continue;
                    }

                    Policy.RemoveAt(i);
                    Policy.Insert(i, newValues);
                    PolicyTextSet.Remove(PolicyValues.ToKey(oldValues));
                    PolicyTextSet.Add(PolicyValues.ToKey(newValues));
                    Changed();
                    return true;
                }
            }
            finally
            {
                Lock.ExitWriteLock();
            }

            return true;
        }

        public bool TryUpdatePolicies(IReadOnlyList<IPolicyValues> oldValuesList,
            IReadOnlyList<IPolicyValues> newValuesList)
        {
            if (newValuesList.Any(values => ValidatePolicy(values) is false))
            {
                return false;
            }

            Lock.EnterWriteLock();
            try
            {
                // Resolve all indexes before writing, since newValuesList may reuse rules of oldValuesList.
                int[] indexes = new int[oldValuesList.Count];
                HashSet<int> resolvedIndexes = new();
                for (int i = 0; i < oldValuesList.Count; i++)
                {
                    IPolicyValues oldValues = oldValuesList[i];
                    int index = Policy.FindIndex(v => v.Equals(oldValues));
                    if (index is -1 || resolvedIndexes.Add(index) is false)
                    {
                        return false;
                    }

                    indexes[i] = index;
                }

                foreach (IPolicyValues oldValues in oldValuesList)
                {
                    PolicyTextSet.Remove(PolicyValues.ToKey(oldValues));
                }

                for (int i = 0; i < newValuesList.Count; i++)
                {
                    Policy[indexes[i]] = newValuesList[i];
                    PolicyTextSet.Add(PolicyValues.ToKey(newValuesList[i]));
                }

                Changed();
            }
            finally
            {
                Lock.ExitWriteLock();
            }

            return true;
        }

        public bool TryRemovePolicy(IPolicyValues values)
        {
            if (ContainsPolicy(values) is false)
            {
                return false;
            }

            Lock.EnterWriteLock();
            try
            {
                for (int i = 0; i < Policy.Count; i++)
                {
                    IPolicyValues v = Policy[i];
                    if (v.Equals(values) is false)
                    {
                        continue;
                    }

                    Policy.RemoveAt(i);
                    PolicyTextSet.Remove(PolicyValues.ToKey(values));
                    Changed();
                    return true;
                }
            }
            finally
            {
                Lock.ExitWriteLock();
            }

            return true;
        }

        public void RemovePolicies(IEnumerable<IPolicyValues> valuesList)
        {
            Lock.EnterWriteLock();
            try
            {
                HashSet<string> keys = new();
                foreach (IPolicyValues values in valuesList)
                {
                    string key = PolicyValues.ToKey(values);
                    if (PolicyTextSet.Contains(key))
                    {
                        keys.Add(key);
                    }
                }

                if (keys.Count is 0)
                {
                    return;
                }

                List<IPolicyValues> policy = Policy;
                int size = 0;
                for (int i = 0; i < policy.Count; i++)
                {
                    IPolicyValues values = policy[i];
                    if (keys.Count > 0)
                    {
                        string key = PolicyValues.ToKey(values);
                        if (keys.Remove(key))
                        {
                            PolicyTextSet.Remove(key);
                            continue;
                        }
                    }

                    policy[size++] = values;
                }

                policy.RemoveRange(size, policy.Count - size);
                Changed();
            }
            finally
            {
                Lock.ExitWriteLock();
            }
        }

        public void ClearPolicy()
        {
            Lock.EnterWriteLock();
            try
            {
                Policy = new List<IPolicyValues>();
                PolicyTextSet.Clear();
                Changed();
            }
            finally
            {
                Lock.ExitWriteLock();
            }
        }

        private bool TrySortPoliciesByPriority()
        {
            if (_assertion.TryGetPriorityIndex(out int priorityIndex) is false)
            {
                return false;
            }

            int PolicyComparison(IPolicyValues p1, IPolicyValues p2)
            {
                string priorityString1 = p1[priorityIndex];
                string priorityString2 = p2[priorityIndex];

                if (int.TryParse(priorityString1, out int priority1) is false
                    || int.TryParse(priorityString2, out int priority2) is false)
                {
                    return string.CompareOrdinal(priorityString1, priorityString2);
                }

                return priority1 - priority2;
            }

            Lock.EnterWriteLock();
            try
            {
                Policy.Sort(PolicyComparison);
                Changed();
            }
            finally
            {
                Lock.ExitWriteLock();
            }

            return true;
        }

        private bool TrySortPoliciesBySubjectHierarchy(Dictionary<string, int> subjectHierarchyMap)
        {
            if (_assertion.TryGetDomainIndex(out int domainIndex) is false)
            {
                domainIndex = -1;
            }

            if (_assertion.TryGetSubjectIndex(out int subjectIndex) is false)
            {
                return false;
            }

            int PolicyComparison(IPolicyValues p1, IPolicyValues p2)
            {
                string domain1 = "", domain2 = "";
                if (domainIndex != -1)
                {
                    domain1 = p1[domainIndex];
                    domain2 = p2[domainIndex];
                }

                string name1 = RoleAssertion.GetNameWithDomain(domain1, p1[subjectIndex]);
                string name2 = RoleAssertion.GetNameWithDomain(domain2, p2[subjectIndex]);

                return subjectHierarchyMap[name1] - subjectHierarchyMap[name2];
            }


            Lock.EnterWriteLock();
            try
            {
                Policy.Sort(PolicyComparison);
                Changed();
            }
            finally
            {
                Lock.ExitWriteLock();
            }

            return true;
        }

        private bool TryAddPolicyByPriority(IPolicyValues values, int priorityIndex)
        {
            if (int.TryParse(values[priorityIndex], out int priority) is false)
            {
                return false;
            }

            bool LastLessOrEqualPriority(IPolicyValues v)
            {
                return int.Parse(v[priorityIndex]) <= priority;
            }

            Lock.EnterWriteLock();
            try
            {
                int lastIndex = Policy.FindLastIndex(LastLessOrEqualPriority);
                Policy.Insert(lastIndex + 1, values);
                PolicyTextSet.Add(PolicyValues.ToKey(values));
                Changed();
            }
            finally
            {
                Lock.ExitWriteLock();
            }

            return true;
        }


        internal bool TrySortPolicyByPriority()
        {
            if (_assertion.TryGetPriorityIndex(out int priorityIndex) is false)
            {
                return false;
            }

            int PolicyComparison(IPolicyValues p1, IPolicyValues p2)
            {
                string priorityString1 = p1[priorityIndex];
                string priorityString2 = p2[priorityIndex];

                if (int.TryParse(priorityString1, out int priority1) is false
                    || int.TryParse(priorityString2, out int priority2) is false)
                {
                    return string.CompareOrdinal(priorityString1, priorityString2);
                }

                return priority1 - priority2;
            }

            Lock.EnterWriteLock();
            try
            {
                Policy.Sort(PolicyComparison);
                Changed();
            }
            finally
            {
                Lock.ExitWriteLock();
            }

            return true;
        }

        internal bool TrySortPoliciesBySubjectHierarchy(IDictionary<string, int> subjectHierarchyMap,
            Func<string, string, string> nameFormatter)
        {
            if (_assertion.TryGetDomainIndex(out int domainIndex) is false)
            {
                domainIndex = -1;
            }

            if (_assertion.TryGetSubjectIndex(out int subjectIndex) is false)
            {
                return false;
            }


            int GetSubjectLevel(IPolicyValues policy)
            {
                string domain = domainIndex != -1 ? policy[domainIndex] : "";
                string name = nameFormatter(domain, policy[subjectIndex]);
                return subjectHierarchyMap.TryGetValue(name, out int level) ? level : 0;
            }

            Lock.EnterWriteLock();
            try
            {
                List<IPolicyValues> sortedPolicy = Policy.OrderByDescending(GetSubjectLevel).ToList();
                Policy.Clear();
                Policy.AddRange(sortedPolicy);
                Changed();
            }
            finally
            {
                Lock.ExitWriteLock();
            }

            return true;
        }

        private void Changed() => Interlocked.Increment(ref _version);

        /// <summary>
        /// Gets the positions in policy of the rules holding each value of the field, in policy order.
        /// Returns null when a rule does not fit the policy definition, so that the enforcer evaluates
        /// every rule and reports the error as before. The caller must hold the read lock.
        /// </summary>
        internal Dictionary<string, int[]> GetValueIndex<TPolicy>(List<IPolicyValues> policy, int field)
            where TPolicy : IPolicyValues
        {
            long version = Interlocked.Read(ref _version);
            ValueIndex index = GetCurrentValueIndex(policy, field, version);
            if (index is not null)
            {
                return index.Buckets;
            }

            lock (_valueIndexLock)
            {
                index = GetCurrentValueIndex(policy, field, version);
                if (index is not null)
                {
                    return index.Buckets;
                }

                index = new ValueIndex(policy, version, BuildValueIndex<TPolicy>(policy, field));
                ValueIndex[] indexes = _valueIndexes ?? new ValueIndex[RequiredValuesCount];
                Volatile.Write(ref indexes[field], index);
                Volatile.Write(ref _valueIndexes, indexes);
                return index.Buckets;
            }
        }

        private ValueIndex GetCurrentValueIndex(List<IPolicyValues> policy, int field, long version)
        {
            ValueIndex[] indexes = Volatile.Read(ref _valueIndexes);
            if (indexes is null || field >= indexes.Length)
            {
                return null;
            }

            ValueIndex index = Volatile.Read(ref indexes[field]);
            return index is not null && index.Policy == policy && index.Version == version
                   && index.Count == policy.Count
                ? index
                : null;
        }

        private Dictionary<string, int[]> BuildValueIndex<TPolicy>(List<IPolicyValues> policy, int field)
            where TPolicy : IPolicyValues
        {
            int requiredCount = RequiredValuesCount;
            var lists = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (int i = 0; i < policy.Count; i++)
            {
                IPolicyValues values = policy[i];
                if (values is not TPolicy || values.Count != requiredCount)
                {
                    return null;
                }

                string value = values[field];
                if (value is null)
                {
                    return null;
                }

                if (lists.TryGetValue(value, out List<int> list) is false)
                {
                    list = new List<int>();
                    lists[value] = list;
                }
                list.Add(i);
            }

            var buckets = new Dictionary<string, int[]>(lists.Count, StringComparer.Ordinal);
            foreach (KeyValuePair<string, List<int>> pair in lists)
            {
                buckets[pair.Key] = pair.Value.ToArray();
            }
            return buckets;
        }

        private sealed class ValueIndex
        {
            internal ValueIndex(List<IPolicyValues> policy, long version, Dictionary<string, int[]> buckets)
            {
                Policy = policy;
                Version = version;
                Count = policy.Count;
                Buckets = buckets;
            }

            internal List<IPolicyValues> Policy { get; }
            internal long Version { get; }
            internal int Count { get; }
            internal Dictionary<string, int[]> Buckets { get; }
        }
    }
}
