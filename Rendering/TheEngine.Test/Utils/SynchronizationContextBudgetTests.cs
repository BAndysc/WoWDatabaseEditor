using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using TheEngine.Utils;

namespace TheEngine.Test.Utils
{
    public class SynchronizationContextBudgetTests
    {
        private const int WorkMs = 5;

        private static TheEngineSynchronizationContext Context() => new(null!, Environment.CurrentManagedThreadId);

        private static void PostWork(TheEngineSynchronizationContext context, List<int> ran, int count)
        {
            for (int i = 0; i < count; ++i)
            {
                int number = i;
                context.Post(_ =>
                {
                    ran.Add(number);
                    Thread.Sleep(WorkMs);
                }, null!);
            }
        }

        [Test]
        public void WorkOverTheBudgetWaitsForTheNextFramesInOrder()
        {
            var context = Context();
            var ran = new List<int>();
            PostWork(context, ran, 8);
            TheEngineSynchronizationContext.SetFrameInterval(16);

            context.ExecuteTasks();
            Assert.That(ran.Count, Is.InRange(1, 6), "a part of the work, not all of it");

            for (int frame = 0; frame < 20 && ran.Count < 8; ++frame)
                context.ExecuteTasks();
            Assert.AreEqual(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, ran.ToArray());
        }

        [Test]
        public void WhatIsPostedLaterRunsAfterWhatWaits()
        {
            var context = Context();
            var ran = new List<int>();
            PostWork(context, ran, 6);
            TheEngineSynchronizationContext.SetFrameInterval(16);
            context.ExecuteTasks();
            context.Post(_ => ran.Add(100), null!);

            for (int frame = 0; frame < 20 && ran.Count < 7; ++frame)
                context.ExecuteTasks();
            Assert.AreEqual(100, ran[^1]);
            Assert.AreEqual(7, ran.Count);
        }

        [Test]
        public void EverythingRunsWhenNoFrameFollows()
        {
            var context = Context();
            var ran = new List<int>();
            PostWork(context, ran, 6);
            TheEngineSynchronizationContext.SetFrameInterval(16);

            context.ExecuteTasks(everything: true);
            Assert.AreEqual(6, ran.Count);
        }

        [Test]
        public void FramesFarApartHaveMoreTime()
        {
            TheEngineSynchronizationContext.SetFrameInterval(16.7);
            double usual = TheEngineSynchronizationContext.FrameBudgetMs;
            TheEngineSynchronizationContext.SetFrameInterval(33.4);
            double slow = TheEngineSynchronizationContext.FrameBudgetMs;
            TheEngineSynchronizationContext.SetFrameInterval(1000);
            double stalled = TheEngineSynchronizationContext.FrameBudgetMs;
            TheEngineSynchronizationContext.SetFrameInterval(2);
            double fast = TheEngineSynchronizationContext.FrameBudgetMs;
            TheEngineSynchronizationContext.SetFrameInterval(1);
            double faster = TheEngineSynchronizationContext.FrameBudgetMs;

            Assert.Greater(slow, usual);
            Assert.AreEqual(slow, stalled, "a long frame doesn't make the next one long too");
            Assert.LessOrEqual(fast, usual);
            Assert.Greater(fast, 2, "more than a whole frame of a fast view, or loading takes ages");
            Assert.AreEqual(fast, faster, "never less than the least");
        }
    }
}
