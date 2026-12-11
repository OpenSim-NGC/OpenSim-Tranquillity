using Microsoft.Extensions.Logging;
using OpenSim.Framework;

/*
 * Copyright (c) Contributors, http://opensimulator.org/
 * See CONTRIBUTORS.TXT for a full list of copyright holders.
 *
 * Redistribution and use in source and binary forms, with or without
 * modification, are permitted provided that the following conditions are met:
 *     * Redistributions of source code must retain the above copyright
 *       notice, this list of conditions and the following disclaimer.
 *     * Redistributions in binary form must reproduce the above copyright
 *       notice, this list of conditions and the following disclaimer in the
 *       documentation and/or other materials provided with the distribution.
 *     * Neither the name of the OpenSimulator Project nor the
 *       names of its contributors may be used to endorse or promote products
 *       derived from this software without specific prior written permission.
 *
 * THIS SOFTWARE IS PROVIDED BY THE DEVELOPERS ``AS IS'' AND ANY
 * EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
 * WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
 * DISCLAIMED. IN NO EVENT SHALL THE CONTRIBUTORS BE LIABLE FOR ANY
 * DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
 * (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
 * LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
 * ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
 * (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
 * SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
 */

namespace OpenSim.Framework.Console;

public class ConsoleLevel
{
    public string m_string;

    ConsoleLevel(string v)
    {
        m_string = v;
    }

    static public implicit operator ConsoleLevel(string s)
    {
        return new ConsoleLevel(s);
    }

    public static string ToString(ConsoleLevel s)
    {
        return s.m_string;
    }

    public override string ToString()
    {
        return m_string;
    }
}


public class ConsoleBase : IConsole
{
//        private static readonly ILogger m_log = LoggerProvider.CreateLogger(MethodBase.GetCurrentMethod().DeclaringType);

    protected string prompt = "# ";

    public IScene ConsoleScene { get; set; }

    public string DefaultPrompt { get; set; }

    public ConsoleBase(string defaultPrompt)
    {
        DefaultPrompt = defaultPrompt;
    }

    public virtual void LockOutput()
    {
    }

    public virtual void UnlockOutput()
    {
    }

    public virtual void Output(string format)
    {
        System.Console.WriteLine(format);
    }

    public virtual void Output(string format, params object[] components)
    {
        //string level = null;
        if (components != null && components.Length > 0)
        {
            ConsoleLevel cl = components[0] as ConsoleLevel;
            if (cl != null)
            {
                //level = cl.ToString();
                if (components.Length > 1)
                {
                    object[] tmp = new object[components.Length - 1];
                    Array.Copy(components, 1, tmp, 0, components.Length - 1);
                    components = tmp;
                }
                else
                    components = null;
            }
        }

        string text = (components == null || components.Length == 0) ? format : String.Format(format, components);

        System.Console.WriteLine(text);
    }

    /// <summary>
    /// Whether a question can be put to someone at this console. False when standard input is not a terminal: a
    /// server started with --background, as a service, or with its input redirected. Nobody would answer, and the
    /// local console cannot read keys from redirected input at all.
    /// </summary>
    public virtual bool CanPrompt => !System.Console.IsInputRedirected;

    /// <summary>
    /// The answer to a question nobody can be asked: its default, said on the console so the choice is on record,
    /// or, with no default, an error naming the question, so the setting can be put in the configuration instead.
    /// </summary>
    protected string Unanswered(string p, string def)
    {
        if (def != null)
        {
            Output("No console input: \"{0}\" takes its default, \"{1}\".", p, def);
            return def;
        }
        throw new InvalidOperationException(
            $"\"{p}\" needs an answer, but this console has no input (started with --background, as a service, or with " +
            "input redirected). Give the value in the configuration instead.");
    }

    public string Prompt(string p)
    {
        if (!CanPrompt)
            return Unanswered(p, null);
        return ReadLine(String.Format("{0}: ", p), false, true);
    }

    public string Prompt(string p, string def)
    {
        if (!CanPrompt)
            return Unanswered(p, def);
        string ret = ReadLine(String.Format("{0} [{1}]: ", p, def), false, true);
        if (ret.Length == 0)
            ret = def;

        return ret;
    }

    public string Prompt(string p, List<char> excludedCharacters)
    {
        bool itisdone = false;
        string ret = String.Empty;
        while (!itisdone)
        {
            itisdone = true;
            ret = Prompt(p);

            foreach (char c in excludedCharacters)
            {
                if (ret.Contains(c.ToString()))
                {
                    System.Console.WriteLine("The character \"" + c.ToString() + "\" is not permitted.");
                    itisdone = false;
                }
            }
        }

        return ret;
    }

    public virtual string Prompt(string p, string def, List<char> excludedCharacters, bool echo = true)
    {
        if (!CanPrompt)
            return Unanswered(p, def);
        bool itisdone = false;
        string ret = String.Empty;
        while (!itisdone)
        {
            itisdone = true;

            if (def == null)
                ret = ReadLine(String.Format("{0}: ", p), false, echo);
            else
                ret = ReadLine(String.Format("{0} [{1}]: ", p, def), false, echo);

            if (ret.Length == 0 && def != null)
            {
                ret = def;
            }
            else
            {
                if (excludedCharacters != null)
                {
                    foreach (char c in excludedCharacters)
                    {
                        if (ret.Contains(c.ToString()))
                        {
                            System.Console.WriteLine("The character \"" + c.ToString() + "\" is not permitted.");
                            itisdone = false;
                        }
                    }
                }
            }
        }

        return ret;
    }

    // Displays a command prompt and returns a default value, user may only enter 1 of 2 options
    public virtual string Prompt(string prompt, string defaultresponse, List<string> options)
    {
        // With nobody to answer, a default that is not one of the options would be refused and asked again forever.
        if (!CanPrompt && !options.Contains(defaultresponse))
            return Unanswered(prompt, null);

        bool itisdone = false;
        string optstr = String.Empty;
        foreach (string s in options)
            optstr += " " + s;

        string temp = Prompt(prompt, defaultresponse);
        while (itisdone == false)
        {
            if (options.Contains(temp))
            {
                itisdone = true;
            }
            else
            {
                System.Console.WriteLine("Valid options are" + optstr);
                temp = Prompt(prompt, defaultresponse);
            }
        }
        return temp;
    }

    public virtual string ReadLine(string p, bool isCommand, bool e)
    {
        System.Console.Write("{0}", p);
        string cmdinput = System.Console.ReadLine();

        return cmdinput;
    }

    public virtual void WriteLine(string s)
    {
        Output(s);
    }
}
