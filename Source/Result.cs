using System;

namespace AsyncAutosave
{
    internal sealed class Result<T>
    {
        private readonly T _value;
        private readonly Exception _error;

        private Result(T value, Exception error)
        {
            _value = value;
            _error = error;
        }

        public bool IsOk => _error == null;

        public bool IsErr => _error != null;

        public static Result<T> Ok(T value)
        {
            return new Result<T>(value, null);
        }

        public static Result<T> Err(Exception error)
        {
            return new Result<T>(default, error ?? throw new ArgumentNullException(nameof(error)));
        }

        public Result<TOut> AndThen<TOut>(Func<T, Result<TOut>> next)
        {
            return IsOk ? next(_value) : Result<TOut>.Err(_error);
        }

        public Result<TOut> Map<TOut>(Func<T, TOut> map)
        {
            return IsOk ? Result<TOut>.Ok(map(_value)) : Result<TOut>.Err(_error);
        }

        public TOut MapOrElse<TOut>(Func<Exception, TOut> err, Func<T, TOut> ok)
        {
            return IsOk ? ok(_value) : err(_error);
        }

        public Result<T> Inspect(Action<T> effect)
        {
            if (IsOk)
            {
                effect(_value);
            }
            return this;
        }

        public Result<T> InspectErr(Action<Exception> effect)
        {
            if (IsErr)
            {
                effect(_error);
            }
            return this;
        }
    }

    // Enables C# equivalent of Result<(), E>
    internal readonly struct Unit
    {
        public static readonly Unit Value = default;
    }

    internal static class Result
    {
        public static Result<T> Try<T>(Func<T> f)
        {
            try
            {
                return Result<T>.Ok(f());
            }
            catch (Exception e)
            {
                return Result<T>.Err(e);
            }
        }

        public static Result<Unit> Try(Action effect)
        {
            return Try(() =>
            {
                effect();
                return Unit.Value;
            });
        }

        public static Result<Unit> Ensure(bool condition, Func<Exception> error)
        {
            return condition ? Result<Unit>.Ok(Unit.Value) : Result<Unit>.Err(error());
        }
    }
}
