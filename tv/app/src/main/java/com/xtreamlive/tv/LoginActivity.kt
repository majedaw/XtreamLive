package com.xtreamlive.tv

import android.app.Activity
import android.content.Intent
import android.os.Bundle
import android.view.View
import android.widget.Button
import android.widget.EditText
import android.widget.TextView
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

/** Sign-in screen (shown when no login is saved, or the saved one stopped working). */
class LoginActivity : Activity() {
    private val scope = MainScope()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContentView(R.layout.activity_login)
        val store = Store(this)
        val server = findViewById<EditText>(R.id.server)
        val user = findViewById<EditText>(R.id.username)
        val pass = findViewById<EditText>(R.id.password)
        val error = findViewById<TextView>(R.id.error)
        val button = findViewById<Button>(R.id.signIn)

        server.setText(store.server)
        user.setText(store.username)
        intent.getStringExtra("message")?.let { error.text = it; error.visibility = View.VISIBLE }
        (if (store.server.isEmpty()) server else pass).requestFocus()

        button.setOnClickListener {
            error.visibility = View.GONE
            button.isEnabled = false
            button.text = "Signing in…"
            scope.launch {
                try {
                    val api = XtreamApi(server.text.toString(), user.text.toString(), pass.text.toString())
                    api.login()
                    val changed = api.baseUrl != store.server || api.username != store.username
                    if (changed) store.signOut() // other account: forget its channel memory and cache
                    store.server = api.baseUrl
                    store.username = api.username
                    store.password = pass.text.toString()
                    startActivity(Intent(this@LoginActivity, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP))
                    finish()
                } catch (e: XtreamException) {
                    error.text = e.message; error.visibility = View.VISIBLE
                } catch (e: Exception) {
                    error.text = "Sign-in failed: ${e.message}"; error.visibility = View.VISIBLE
                } finally {
                    button.isEnabled = true
                    button.text = "Sign in"
                }
            }
        }
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }
}
