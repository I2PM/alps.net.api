using System;
using System.Text;

namespace Alps.Api
{
    /// <summary>
    /// How a program identifies itself to a server (see <see cref="HttpLocation.WithCredentials"/>). The library asks
    /// for the credentials once for every reading or writing, so a function (<see cref="From"/>) or an own subclass can
    /// fetch them from a key store, ask the user, or renew a token. They are never stored in a model or shown in
    /// messages.
    /// </summary>
    public abstract class ModelCredentials
    {
        /// <summary>
        /// The value of the <c>Authorization</c> header, or null for none. Called on the thread that opens or saves the
        /// model; an exception from here reaches the caller unchanged.
        /// </summary>
        public abstract string? GetAuthorization();

        /// <summary>A user name and a password (HTTP basic authentication).</summary>
        /// <exception cref="ArgumentException">The user name contains a colon.</exception>
        public static ModelCredentials Basic(string user, string password)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            if (password == null) throw new ArgumentNullException(nameof(password));
            if (user.IndexOf(':') >= 0) throw new ArgumentException("A user name cannot contain a colon", nameof(user));
            var value = "Basic " + Convert.ToBase64String(new UTF8Encoding(false).GetBytes(user + ":" + password));
            return new Function(() => value);
        }

        /// <summary>A token, for example from a single sign-on (HTTP bearer authentication).</summary>
        public static ModelCredentials Bearer(string token)
        {
            var value = "Bearer " + (token ?? throw new ArgumentNullException(nameof(token)));
            return new Function(() => value);
        }

        /// <summary>
        /// Credentials from a function that returns the whole value of the <c>Authorization</c> header, such as
        /// <c>"Bearer " + token</c>, or null for none.
        /// </summary>
        public static ModelCredentials From(Func<string?> authorization) =>
            new Function(authorization ?? throw new ArgumentNullException(nameof(authorization)));

        private sealed class Function : ModelCredentials
        {
            private readonly Func<string?> authorization;

            public Function(Func<string?> authorization) => this.authorization = authorization;

            public override string? GetAuthorization() => authorization();
        }
    }
}
