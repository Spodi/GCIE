using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace GCIE.Cli
{
    internal struct HashCheckSummary
    {
        /// <summary>Number of files given as input (not extracted ones) that could be checked.</summary>
        public int InputsChecked;
        /// <summary>Number of files whose check reported an error.</summary>
        public int Errors;
    }

    /// <summary>
    /// Checks ROMs in the background: first it updates the lists of supported ROMs, then it checks every ROM as soon as
    /// it is added, while the extraction goes on. Messages and results are passed on by the main thread (Receive),
    /// so they don't get mixed into other output.
    /// </summary>
    internal sealed class HashCheck
    {
        private readonly BlockingCollection<KeyValuePair<string, bool>> input = new BlockingCollection<KeyValuePair<string, bool>>();
        private readonly QueuedLog queue = new QueuedLog();
        private readonly ILog log;
        private readonly bool jsonLines;
        private readonly Task task;
        private int queued;
        private int inputsChecked;
        private int errors;

        public HashCheck(bool noUpdate, ILog log, bool jsonLines)
        {
            this.log = log;
            this.jsonLines = jsonLines;
            task = Task.Run(() =>
            {
                HashList hashes = new HashList(AppPaths.CacheDirectory, queue);
                hashes.Load(noUpdate);
                foreach (KeyValuePair<string, bool> item in input.GetConsumingEnumerable())
                {
                    RomCheckResult result = hashes.Check(item.Key, out bool error);
                    if (error)
                    {
                        Interlocked.Increment(ref errors);
                    }
                    if (result != null)
                    {
                        if (item.Value)
                        {
                            Interlocked.Increment(ref inputsChecked);
                        }
                        queue.Enqueue(_ => Print(result));
                    }
                }
            });
        }

        /// <param name="isInput">true: a file given as input; false: a ROM extracted from an image.</param>
        public void Add(string path, bool isInput)
        {
            input.Add(new KeyValuePair<string, bool>(path, isInput));
            queued++;
        }

        /// <summary>Passes on the messages and results that arrived so far.</summary>
        public void Receive()
        {
            queue.Drain(log);
        }

        /// <summary>No more ROMs follow: waits for the remaining ones and passes on everything.</summary>
        public HashCheckSummary Finish()
        {
            input.CompleteAdding();
            if (queued == 0)
            {
                // The check was started before the extraction, but no ROM arrived (e.g. its export failed): nothing to
                // check, so don't wait for the update. The task runs on a background thread and ends with the program.
                // If that happens just while the list is replaced, the next run finishes it (TextFile.FinishInterruptedWrite).
                Receive();
                return new HashCheckSummary();
            }
            try
            {
                while (!task.Wait(50))
                {
                    Receive();
                }
            }
            catch (AggregateException e)
            {
                Receive();
                log.Error("Could not check the ROMs. " + Errors.GetInnerMessage(e));
                return new HashCheckSummary { InputsChecked = inputsChecked, Errors = errors + 1 };
            }
            Receive();
            return new HashCheckSummary { InputsChecked = inputsChecked, Errors = errors };
        }

        private void Print(RomCheckResult result)
        {
            if (jsonLines)
            {
                Console.Out.WriteLine(Json.Serialize(result.ToJson(), false, true));
            }
            else
            {
                Console.Out.WriteLine();
                Console.Out.WriteLine(ConsoleUtil.FormatResult(result));
            }
        }
    }
}
