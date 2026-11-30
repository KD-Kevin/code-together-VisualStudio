function canUseFavoriteColor(roster, localUserId, color) {
    const requested = color.toLowerCase();
    let currentUser;
    for (let i = 0; i < roster.length; i++) {
        const user = roster[i];
        if (user.userId === localUserId) currentUser = user;
        else if (user.color?.toLowerCase() === requested) return false;
    }
    return currentUser !== undefined && currentUser.color?.toLowerCase() !== requested;
}

module.exports = { canUseFavoriteColor };
