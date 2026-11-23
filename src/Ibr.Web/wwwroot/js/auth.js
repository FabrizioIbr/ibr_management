window.ibrAuth = {
    logout: async () => {
        await fetch('/api/auth/logout', {
            method: 'POST',
            credentials: 'include'
        });
    },

    impersonate: async (employeeId) => {
        try {
            const response = await fetch('/api/impersonation', {
                method: 'POST',
                credentials: 'include',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ employeeId })
            });

            return response.ok;
        } catch {
            return false;
        }
    },

    impersonationActive: async () => {
        try {
            const response = await fetch('/api/impersonation/status', {
                credentials: 'include'
            });

            if (!response.ok) {
                return true;
            }

            const data = await response.json();
            return data.impersonating === true;
        } catch {
            return true;
        }
    },

    renewImpersonation: async () => {
        try {
            const response = await fetch('/api/impersonation/renew', {
                method: 'POST',
                credentials: 'include'
            });

            return response.ok;
        } catch {
            return false;
        }
    },

    stopImpersonation: async () => {
        try {
            await fetch('/api/impersonation/stop', {
                method: 'POST',
                credentials: 'include'
            });
        } catch {
            // La recarga forzada de la página vuelve a leer la cookie; si falla, se queda la actual.
        }
    }
};
