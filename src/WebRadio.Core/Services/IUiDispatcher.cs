using System;

namespace WebRadio.Core.Services
{
    public interface IUiDispatcher
    {
        void Post(Action action);
    }
}
