let antiforgeryToken = null;

async function getAntiforgeryToken() {
    if (antiforgeryToken) {
        return antiforgeryToken;
    }

    const response = await fetch('/api/impersonation/antiforgery', {
        credentials: 'include'
    });

    if (!response.ok) {
        return null;
    }

    const data = await response.json();
    antiforgeryToken = data.token;
    return antiforgeryToken;
}

async function postWithAntiforgery(url, body) {
    const token = await getAntiforgeryToken();

    return fetch(url, {
        method: 'POST',
        credentials: 'include',
        headers: {
            'Content-Type': 'application/json',
            'RequestVerificationToken': token ?? ''
        },
        body: body ? JSON.stringify(body) : undefined
    });
}

window.ibrAuth = {
    logout: async () => {
        await fetch('/api/auth/logout', {
            method: 'POST',
            credentials: 'include'
        });
    },

    impersonate: async (employeeId) => {
        try {
            const response = await postWithAntiforgery('/api/impersonation', { employeeId });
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
            const response = await postWithAntiforgery('/api/impersonation/renew');
            return response.ok;
        } catch {
            return false;
        }
    },

    stopImpersonation: async () => {
        try {
            await postWithAntiforgery('/api/impersonation/stop');
        } catch {
            // La recarga forzada de la página vuelve a leer la cookie; si falla, se queda la actual.
        }
    }
};
