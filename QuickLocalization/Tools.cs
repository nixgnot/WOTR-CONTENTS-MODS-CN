using System;
using System.Collections.Generic;

namespace QuickLocalization
{
    public static class Tools
    {
        public static IEnumerable<TSource> Distinct<TSource, TKey>(
            this IEnumerable<TSource> source,
            Func<TSource, TKey> keySelector,
            IEqualityComparer<TKey> comparer = null)
        {
            var hashSet = comparer != null
                ? new HashSet<TKey>(comparer)
                : new HashSet<TKey>();

            foreach (TSource element in source)
            {
                if (hashSet.Add(keySelector(element)))
                {
                    yield return element;
                }
            }
        }
    }
}
